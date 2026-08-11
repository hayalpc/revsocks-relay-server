package com.revsocksrelay.agent.agent

import com.revsocksrelay.agent.net.NetworkKind
import com.revsocksrelay.agent.net.NetworkProvider
import com.revsocksrelay.agent.net.NetworkSockets
import com.revsocksrelay.agent.net.NetworkUnavailableException
import com.revsocksrelay.agent.protocol.Frame
import com.revsocksrelay.agent.protocol.FrameType
import com.revsocksrelay.agent.protocol.FramedConnection
import com.revsocksrelay.agent.protocol.Messages
import com.revsocksrelay.agent.protocol.ProtocolException
import com.revsocksrelay.agent.protocol.Socks5
import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.Job
import kotlinx.coroutines.channels.Channel
import kotlinx.coroutines.coroutineScope
import kotlinx.coroutines.delay
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.isActive
import kotlinx.coroutines.launch
import kotlinx.coroutines.withContext
import kotlinx.coroutines.withTimeoutOrNull
import org.json.JSONObject
import java.io.IOException
import java.net.ConnectException
import java.net.NoRouteToHostException
import java.net.PortUnreachableException
import java.net.Socket
import java.net.SocketTimeoutException
import java.net.UnknownHostException
import java.util.Collections
import java.util.concurrent.atomic.AtomicInteger
import kotlin.coroutines.coroutineContext
import kotlin.math.min

enum class LinkState { STOPPED, CONNECTING, REGISTERED, RECONNECTING, REJECTED, ERROR }

data class LinkStatus(
    val state: LinkState = LinkState.STOPPED,
    val detail: String = "",
    val idleWorkers: Int = 0,
    val sessions: Long = 0,
)

private class RegistrationRejected(message: String) : Exception(message)

/**
 * Runs a single profile: a persistent control connection, reconnection on drop,
 * feeding of the worker pool, and connecting to the target and relaying when work arrives.
 *
 * Speaks the same protocol as ProfileRunner in the desktop agent.
 */
class AgentLink(
    private val settings: Settings,
    val profile: Profile,
    private val networks: NetworkProvider,
    private val scope: CoroutineScope,
    private val log: (String) -> Unit,
) {

    private val _status = MutableStateFlow(LinkStatus())
    val status: StateFlow<LinkStatus> = _status

    private val idleWorkers = AtomicInteger(0)
    private val sessions = AtomicInteger(0)
    private val poolSignal = Channel<Unit>(Channel.CONFLATED)

    /**
     * Blocking socket reads aren't interrupted by coroutine cancellation; a worker
     * waiting in the pool with soTimeout=0 would hang forever. Tracking open sockets
     * and closing them on stop is the only reliable way.
     */
    private val openSockets: MutableSet<Socket> = Collections.synchronizedSet(mutableSetOf())

    @Volatile
    private var poolTarget = 4

    private var job: Job? = null

    fun start() {
        if (job?.isActive == true) return
        job = scope.launch { runLoop() }
    }

    suspend fun stop() {
        job?.cancel()
        closeOpenSockets()
        runCatching { job?.join() }
        job = null
        idleWorkers.set(0)
        setStatus(LinkState.STOPPED, "Stopped")
    }

    private fun closeOpenSockets() {
        val snapshot = synchronized(openSockets) { openSockets.toList() }
        snapshot.forEach { runCatching { it.close() } }
        openSockets.clear()
    }

    private fun track(socket: Socket) {
        openSockets.add(socket)
    }

    private fun untrack(socket: Socket) {
        openSockets.remove(socket)
    }

    private suspend fun runLoop() {
        var attempt = 0

        while (coroutineContext.isActive) {
            try {
                setStatus(LinkState.CONNECTING, "connecting to ${settings.serverHost}:${settings.serverPort}")
                connectAndServe()
                attempt = 0
                log("Control connection closed.")
            } catch (cancel: CancellationException) {
                throw cancel
            } catch (rejected: RegistrationRejected) {
                setStatus(LinkState.REJECTED, rejected.message ?: "rejected")
                log("Registration rejected: ${rejected.message}")
                attempt = 5 // long wait; won't fix itself
            } catch (error: Throwable) {
                val message = error.message ?: error::class.java.simpleName
                setStatus(LinkState.ERROR, message)
                log("Error: $message")
            }

            if (!coroutineContext.isActive) break

            attempt++
            val waitMs = min(30_000L, 1000L shl min(attempt, 5))
            setStatus(LinkState.RECONNECTING, "retrying in ${waitMs / 1000} s")
            delay(waitMs)
        }

        setStatus(LinkState.STOPPED, "Stopped")
    }

    private suspend fun connectAndServe() {
        val uplink = networks.await(settings.uplink)

        val control = openConnection(uplink)
        try {
            control.socket.soTimeout = HANDSHAKE_TIMEOUT_MS

            val exitLabel = describeExit()
            control.send(
                FrameType.HELLO_CONTROL,
                Messages.helloControl(profile.username, profile.password, exitLabel, VERSION)
            )

            val reply = withContext(Dispatchers.IO) { control.receive() }

            when (reply.type) {
                FrameType.REJECTED ->
                    throw RegistrationRejected(reply.payload?.optString("reason") ?: "unknown reason")

                FrameType.ACCEPTED -> Unit

                else -> throw ProtocolException("Unexpected frame during registration: ${reply.type}")
            }

            val accepted = reply.requirePayload()
            poolTarget = accepted.optInt("poolSize", 4).coerceAtLeast(1)
            val heartbeat = accepted.optInt("heartbeatSeconds", 20).coerceAtLeast(5)

            setStatus(LinkState.REGISTERED, "Registered - exit ${profile.exit.label}")
            log("Registered. Pool target: $poolTarget, heartbeat: $heartbeat s")

            coroutineScope {
                val filler = launch { fillPool() }
                try {
                    control.socket.soTimeout = (heartbeat * 2500)
                    serveControl(control)
                } finally {
                    filler.cancel()
                    idleWorkers.set(0)
                    publish()
                }
            }
        } finally {
            untrack(control.socket)
            control.close()
        }
    }

    private suspend fun serveControl(control: FramedConnection) = withContext(Dispatchers.IO) {
        while (coroutineContext.isActive) {
            val frame = control.receive()

            when (frame.type) {
                FrameType.PING -> control.send(FrameType.PONG)
                FrameType.PONG -> Unit
                FrameType.SPAWN -> {
                    val count = (frame.payload?.optInt("count", 1) ?: 1).coerceIn(1, 16)
                    repeat(count) { spawnWorker() }
                }

                else -> throw ProtocolException("Unexpected frame on control channel: ${frame.type}")
            }
        }
    }

    /** Keeps the pool at the poolTarget level. */
    private suspend fun fillPool() {
        while (coroutineContext.isActive) {
            val deficit = poolTarget - idleWorkers.get()
            repeat(deficit.coerceAtLeast(0)) { spawnWorker() }

            // Wake either when a worker leaves the pool, or check yourself every 2 s.
            withTimeoutOrNull(2000) { poolSignal.receive() }
        }
    }

    private fun spawnWorker() {
        idleWorkers.incrementAndGet()
        publish()
        scope.launch { runWorker() }
    }

    private suspend fun runWorker() {
        var countedIdle = true
        var connection: FramedConnection? = null

        try {
            val uplink = networks.await(settings.uplink)
            connection = openConnection(uplink)

            connection.send(FrameType.HELLO_WORKER, Messages.helloWorker(profile.username, profile.password))

            // Wait indefinitely until work arrives; the server keeps this channel in the pool.
            connection.socket.soTimeout = 0
            val frame = withContext(Dispatchers.IO) { connection.receive() }

            idleWorkers.decrementAndGet()
            countedIdle = false
            poolSignal.trySend(Unit)
            publish()

            if (frame.type != FrameType.TASK)
                throw ProtocolException("Unexpected frame on worker channel: ${frame.type}")

            sessions.incrementAndGet()
            publish()
            handleTask(connection, frame.requirePayload())
        } catch (cancel: CancellationException) {
            throw cancel
        } catch (error: Throwable) {
            log("Worker: ${error.message ?: error::class.java.simpleName}")
            if (countedIdle) runCatching { delay(1000) }
        } finally {
            if (countedIdle) {
                idleWorkers.decrementAndGet()
                poolSignal.trySend(Unit)
                publish()
            }
            connection?.let {
                untrack(it.socket)
                it.close()
            }
        }
    }

    private suspend fun handleTask(connection: FramedConnection, task: JSONObject) {
        val host = task.optString("host")
        val port = task.optInt("port")

        val exitNetwork = try {
            networks.await(profile.exit, timeoutMs = 20_000)
        } catch (error: NetworkUnavailableException) {
            connection.send(
                FrameType.TASK_FAIL,
                Messages.taskFail(Socks5.REP_NETWORK_UNREACHABLE, error.message)
            )
            return
        }

        val target: Socket = try {
            withContext(Dispatchers.IO) {
                NetworkSockets.connect(exitNetwork, host, port, CONNECT_TIMEOUT_MS).also { track(it) }
            }
        } catch (cancel: CancellationException) {
            throw cancel
        } catch (error: Throwable) {
            connection.send(
                FrameType.TASK_FAIL,
                Messages.taskFail(socksCodeOf(error), "$host:$port - ${error.message}")
            )
            return
        }

        try {
            target.soTimeout = 0
            connection.socket.soTimeout = 0

            val bound = target.localAddress?.hostAddress ?: "0.0.0.0"
            connection.send(FrameType.TASK_OK, Messages.taskOk(bound, target.localPort))

            log("$host:$port -> ${profile.exit.label} ($bound)")

            Relay.run(
                leftIn = connection.input,
                leftOut = connection.output,
                leftSocket = connection.socket,
                rightIn = target.getInputStream(),
                rightOut = target.getOutputStream(),
                rightSocket = target,
            )
        } finally {
            untrack(target)
            runCatching { target.close() }
        }
    }

    private suspend fun openConnection(network: android.net.Network?): FramedConnection =
        withContext(Dispatchers.IO) {
            val socket = NetworkSockets.connect(
                network, settings.serverHost, settings.serverPort, CONNECT_TIMEOUT_MS
            )
            track(socket)
            FramedConnection(socket)
        }

    /** The exit identifier sent to the server as information. */
    private fun describeExit(): String {
        if (profile.exit == NetworkKind.AUTOMATIC) return "automatic"
        val address = networks.localAddressOf(networks.current(profile.exit))
        return address ?: profile.exit.name.lowercase()
    }

    private fun socksCodeOf(error: Throwable): Int = when (error) {
        is ConnectException -> Socks5.REP_CONNECTION_REFUSED
        is UnknownHostException -> Socks5.REP_HOST_UNREACHABLE
        is NoRouteToHostException -> Socks5.REP_HOST_UNREACHABLE
        is PortUnreachableException -> Socks5.REP_HOST_UNREACHABLE
        is SocketTimeoutException -> Socks5.REP_TTL_EXPIRED
        is NetworkUnavailableException -> Socks5.REP_NETWORK_UNREACHABLE
        is IOException -> Socks5.REP_NETWORK_UNREACHABLE
        else -> Socks5.REP_GENERAL_FAILURE
    }

    private fun setStatus(state: LinkState, detail: String) {
        _status.value = _status.value.copy(state = state, detail = detail)
        publish()
    }

    private fun publish() {
        _status.value = _status.value.copy(
            idleWorkers = idleWorkers.get().coerceAtLeast(0),
            sessions = sessions.get().toLong(),
        )
    }

    private companion object {
        const val VERSION = "1.0-android"
        const val CONNECT_TIMEOUT_MS = 15_000
        const val HANDSHAKE_TIMEOUT_MS = 20_000
    }
}

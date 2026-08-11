package com.revsocksrelay.agent.net

import android.content.Context
import android.net.ConnectivityManager
import android.net.LinkProperties
import android.net.Network
import android.net.NetworkCapabilities
import android.net.NetworkRequest
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.flow.first
import kotlinx.coroutines.withTimeoutOrNull
import java.net.Inet4Address
import java.net.InetSocketAddress
import java.net.Socket
import java.net.UnknownHostException

enum class NetworkKind {
    /** The operating system's default routing. The socket is not bound to any network. */
    AUTOMATIC,
    WIFI,
    CELLULAR;

    val label: String
        get() = when (this) {
            AUTOMATIC -> "Automatic"
            WIFI -> "Wi-Fi"
            CELLULAR -> "Mobile data"
        }
}

/**
 * Keeps Wi-Fi and cellular networks up at the same time.
 *
 * On Android multiple networks can be active concurrently; with requestNetwork()
 * the cellular connection stays up even while Wi-Fi is on. This way the tunnel can
 * go out over Wi-Fi while the exit is on cellular.
 *
 * Important: bindProcessToNetwork() works process-wide and would prevent us from
 * using two networks at once; that's why per-socket binding is used.
 */
class NetworkProvider(context: Context) {

    private val connectivity =
        context.applicationContext.getSystemService(ConnectivityManager::class.java)!!

    private val states = mutableMapOf<NetworkKind, MutableStateFlow<Network?>>()
    private val callbacks = mutableMapOf<NetworkKind, ConnectivityManager.NetworkCallback>()

    @Synchronized
    fun acquire(kind: NetworkKind) {
        if (kind == NetworkKind.AUTOMATIC || callbacks.containsKey(kind)) return

        val state = MutableStateFlow<Network?>(null)
        states[kind] = state

        val callback = object : ConnectivityManager.NetworkCallback() {
            override fun onAvailable(network: Network) {
                state.value = network
            }

            override fun onLost(network: Network) {
                if (state.value == network) state.value = null
            }
        }
        callbacks[kind] = callback

        val transport = when (kind) {
            NetworkKind.WIFI -> NetworkCapabilities.TRANSPORT_WIFI
            NetworkKind.CELLULAR -> NetworkCapabilities.TRANSPORT_CELLULAR
            NetworkKind.AUTOMATIC -> return
        }

        val request = NetworkRequest.Builder()
            .addTransportType(transport)
            .addCapability(NetworkCapabilities.NET_CAPABILITY_INTERNET)
            .build()

        // requestNetwork without a timeout: the network is kept up as long as the request stays registered.
        connectivity.requestNetwork(request, callback)
    }

    @Synchronized
    fun releaseAll() {
        callbacks.values.forEach { runCatching { connectivity.unregisterNetworkCallback(it) } }
        callbacks.clear()
        states.clear()
    }

    @Synchronized
    private fun stateOf(kind: NetworkKind): StateFlow<Network?>? = states[kind]

    fun current(kind: NetworkKind): Network? =
        if (kind == NetworkKind.AUTOMATIC) null else stateOf(kind)?.value

    /**
     * Waits until the network is ready. Returns null for AUTOMATIC (no binding).
     * @throws NetworkUnavailableException if the time runs out
     */
    suspend fun await(kind: NetworkKind, timeoutMs: Long = 30_000): Network? {
        if (kind == NetworkKind.AUTOMATIC) return null

        acquire(kind)
        val state = stateOf(kind) ?: throw NetworkUnavailableException(kind)

        state.value?.let { return it }

        return withTimeoutOrNull(timeoutMs) { state.first { it != null } }
            ?: throw NetworkUnavailableException(kind)
    }

    /** A network's current local address - reported to the server as information. */
    fun localAddressOf(network: Network?): String? {
        if (network == null) return null
        val link: LinkProperties = connectivity.getLinkProperties(network) ?: return null
        return link.linkAddresses
            .map { it.address }
            .firstOrNull { it is Inet4Address && !it.isLoopbackAddress }
            ?.hostAddress
            ?: link.linkAddresses
                .map { it.address }
                .firstOrNull { !it.isLoopbackAddress }
                ?.hostAddress
    }

    fun isAvailable(kind: NetworkKind): Boolean =
        kind == NetworkKind.AUTOMATIC || current(kind) != null
}

class NetworkUnavailableException(kind: NetworkKind) :
    Exception("${kind.label} connection is not available")

object NetworkSockets {

    /**
     * Opens a TCP connection over the given network. If network is null, system
     * routing is used.
     *
     * DNS is also resolved over the same network (Network.getAllByName): otherwise
     * Wi-Fi's DNS would be used when exiting over cellular.
     */
    fun connect(network: Network?, host: String, port: Int, timeoutMs: Int): Socket {
        if (network == null) {
            val socket = Socket()
            try {
                socket.connect(InetSocketAddress(host, port), timeoutMs)
                return socket
            } catch (error: Throwable) {
                runCatching { socket.close() }
                throw error
            }
        }

        val addresses = try {
            network.getAllByName(host)
        } catch (error: UnknownHostException) {
            throw error
        }

        if (addresses.isNullOrEmpty()) throw UnknownHostException(host)

        var lastError: Throwable? = null

        for (address in addresses) {
            // The socket from socketFactory is bound to this network.
            val socket = network.socketFactory.createSocket()
            try {
                socket.connect(InetSocketAddress(address, port), timeoutMs)
                return socket
            } catch (error: Throwable) {
                lastError = error
                runCatching { socket.close() }
            }
        }

        throw lastError ?: UnknownHostException(host)
    }
}

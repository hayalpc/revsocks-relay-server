package com.revsocksrelay.agent.protocol

import org.json.JSONObject
import java.io.BufferedInputStream
import java.io.BufferedOutputStream
import java.io.Closeable
import java.io.DataInputStream
import java.io.DataOutputStream
import java.io.InputStream
import java.io.OutputStream
import java.net.Socket

class ProtocolException(message: String) : Exception(message)

/**
 * The exact same wire format as the desktop agent:
 *   [uint8 type][uint32 big-endian length][UTF-8 JSON]
 *
 * After TASK_OK is sent, framing ends and the connection switches to raw byte transfer.
 */
enum class FrameType(val code: Int) {
    HELLO_CONTROL(0x01),
    HELLO_WORKER(0x02),
    ACCEPTED(0x10),
    REJECTED(0x11),
    PING(0x20),
    PONG(0x21),
    SPAWN(0x30),
    TASK(0x40),
    TASK_OK(0x41),
    TASK_FAIL(0x42);

    companion object {
        private val byCode = entries.associateBy { it.code }

        fun from(code: Int): FrameType =
            byCode[code] ?: throw ProtocolException("Unknown frame type: 0x%02X".format(code))
    }
}

data class Frame(val type: FrameType, val payload: JSONObject?) {
    fun requirePayload(): JSONObject =
        payload ?: throw ProtocolException("$type frame is missing the expected body")
}

/** SOCKS5 reply codes the server may return (RFC 1928). */
object Socks5 {
    const val REP_GENERAL_FAILURE = 0x01
    const val REP_NETWORK_UNREACHABLE = 0x03
    const val REP_HOST_UNREACHABLE = 0x04
    const val REP_CONNECTION_REFUSED = 0x05
    const val REP_TTL_EXPIRED = 0x06
}

class FramedConnection(val socket: Socket) : Closeable {

    /**
     * Raw transfer must also go through these streams: there may be bytes that were
     * read into the buffers but not yet consumed.
     */
    val input: InputStream = DataInputStream(BufferedInputStream(socket.getInputStream(), BUFFER))
    val output: OutputStream = DataOutputStream(BufferedOutputStream(socket.getOutputStream(), BUFFER))

    private val dataIn get() = input as DataInputStream
    private val dataOut get() = output as DataOutputStream
    private val writeLock = Any()

    fun send(type: FrameType, payload: JSONObject? = null) {
        val body = payload?.toString()?.toByteArray(Charsets.UTF_8) ?: ByteArray(0)
        if (body.size > MAX_PAYLOAD) throw ProtocolException("Frame body too large: ${body.size}")

        synchronized(writeLock) {
            dataOut.writeByte(type.code)
            dataOut.writeInt(body.size)
            if (body.isNotEmpty()) dataOut.write(body)
            dataOut.flush()
        }
    }

    fun receive(): Frame {
        val type = FrameType.from(dataIn.readUnsignedByte())
        val length = dataIn.readInt()

        if (length < 0 || length > MAX_PAYLOAD)
            throw ProtocolException("Frame length out of bounds: $length")

        if (length == 0) return Frame(type, null)

        val body = ByteArray(length)
        dataIn.readFully(body)
        return Frame(type, JSONObject(String(body, Charsets.UTF_8)))
    }

    override fun close() {
        runCatching { socket.close() }
    }

    companion object {
        private const val BUFFER = 32 * 1024
        const val MAX_PAYLOAD = 64 * 1024
    }
}

/** The server side expects camelCase. */
object Messages {

    fun helloControl(username: String, password: String, exitLabel: String, version: String): JSONObject =
        JSONObject()
            .put("username", username)
            .put("password", password)
            .put("exitIp", exitLabel)
            .put("agentVersion", version)

    fun helloWorker(username: String, password: String): JSONObject =
        JSONObject()
            .put("username", username)
            .put("password", password)

    fun taskOk(boundAddress: String, boundPort: Int): JSONObject =
        JSONObject()
            .put("bndAddr", boundAddress)
            .put("bndPort", boundPort)

    fun taskFail(socksCode: Int, message: String?): JSONObject =
        JSONObject()
            .put("socksCode", socksCode)
            .put("message", message ?: "")
}

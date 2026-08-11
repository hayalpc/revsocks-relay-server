package com.revsocksrelay.agent.agent

import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.coroutineScope
import kotlinx.coroutines.launch
import java.io.IOException
import java.io.InputStream
import java.io.OutputStream
import java.net.Socket

object Relay {

    private const val BUFFER = 32 * 1024

    /**
     * Bidirectional raw transfer between two sockets. When one direction hits EOF, the
     * send side of the opposite socket is closed so the other direction can finish its data.
     */
    suspend fun run(
        leftIn: InputStream,
        leftOut: OutputStream,
        leftSocket: Socket,
        rightIn: InputStream,
        rightOut: OutputStream,
        rightSocket: Socket,
    ) = coroutineScope {
        val toRight = launch(Dispatchers.IO) { pump(leftIn, rightOut, rightSocket) }
        val toLeft = launch(Dispatchers.IO) { pump(rightIn, leftOut, leftSocket) }

        toRight.join()
        toLeft.join()
    }

    private fun pump(from: InputStream, to: OutputStream, toSocket: Socket) {
        val buffer = ByteArray(BUFFER)
        try {
            while (true) {
                val read = from.read(buffer)
                if (read < 0) break
                to.write(buffer, 0, read)
                to.flush()
            }
        } catch (_: IOException) {
            // The other side closed; normal termination.
        } finally {
            runCatching { toSocket.shutdownOutput() }
        }
    }
}

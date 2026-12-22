package com.wdtt.plus.ui

import java.io.InputStream
import org.junit.Assert.*
import org.junit.Test

class SshCommandOutputTest {
    private class Received : InputStream() {
        var bytes = byteArrayOf()
        override fun available() = bytes.size
        override fun read(): Int {
            check(bytes.isNotEmpty()) { "attempted blocking read" }
            return (bytes.first().toInt() and 255).also { bytes = bytes.drop(1).toByteArray() }
        }
    }

    @Test fun `partial line returns control so caller can enforce timeout`() {
        val stream = Received().apply { bytes = "partial".toByteArray() }
        val output = SshCommandOutput(stream)
        val lines = mutableListOf<String>()
        output.drain(lines::add)
        assertFalse(output.ready)
        output.drain(lines::add) // No attempt to wait for a newline.
        assertTrue(lines.isEmpty())
        assertEquals("partial", output.finish())
    }

    @Test fun `split UTF8 and CRLF preserve complete progress text`() {
        val text = "Проверка…\r\n"
        val bytes = text.toByteArray()
        val stream = Received().apply { this.bytes = bytes.copyOfRange(0, 1) }
        val output = SshCommandOutput(stream)
        val lines = mutableListOf<String>()
        output.drain(lines::add)
        stream.bytes = bytes.copyOfRange(1, bytes.size)
        output.drain(lines::add)
        assertEquals(listOf("Проверка…"), lines)
    }

    @Test(expected = IllegalStateException::class) fun `unbounded remote line is rejected`() {
        val stream = Received().apply { bytes = ByteArray(17) { 65 } }
        SshCommandOutput(stream, 16).drain { }
    }
}

package com.wdtt.plus.ui

import java.io.ByteArrayOutputStream
import java.io.InputStream

/** Reads only bytes already received; an unfinished line cannot suspend a deadline. */
internal class SshCommandOutput(private val input: InputStream, private val maxLineBytes: Int = 8 * 1024 * 1024) {
    private val pending = ByteArrayOutputStream()
    private val buffer = ByteArray(8192)
    val ready: Boolean get() = input.available() > 0

    fun drain(line: (String) -> Unit) {
        val available = input.available().coerceAtMost(buffer.size)
        if (available == 0) return
        val count = input.read(buffer, 0, available)
        for (index in 0 until count) {
            if (buffer[index] == '\n'.code.toByte()) {
                line(pending.toString(Charsets.UTF_8.name()).trimEnd('\r'))
                pending.reset()
            } else {
                check(pending.size() < maxLineBytes) { "Ответ SSH превышает безопасный размер" }
                pending.write(buffer[index].toInt())
            }
        }
    }

    fun finish(): String? = if (pending.size() == 0) null else {
        pending.toString(Charsets.UTF_8.name()).trimEnd('\r').also { pending.reset() }
    }
}

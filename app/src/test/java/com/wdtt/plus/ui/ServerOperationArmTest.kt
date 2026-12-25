package com.wdtt.plus.ui

import java.io.File
import java.nio.file.Files
import java.nio.file.attribute.PosixFilePermissions
import java.security.MessageDigest
import java.util.UUID
import java.util.concurrent.TimeUnit
import org.junit.Assert.*
import org.junit.Test

class ServerOperationArmTest {
    private class Host : AutoCloseable {
        val root = Files.createTempDirectory("wdtt-arm-").toFile()
        val staging = File(root, "uploads ' \$(touch unexpected)").apply { mkdir() }
        val called = File(root, "called")
        val runtime = File(staging, "server-operation").apply {
            writeText("""
                #!/bin/bash
                set -euo pipefail
                [ "${'$'}1" = arm ]
                [ "${'$'}(stat -c %u -- "${'$'}0")" = "${'$'}(id -u)" ]
                [ "${'$'}(stat -c %a -- "${'$'}0")" = 700 ]
                [ "${'$'}(stat -c %u -- "${'$'}3")" = "${'$'}(id -u)" ]
                [ "${'$'}(stat -c %a -- "${'$'}3")" = 600 ]
                [ "${'$'}(stat -c %h -- "${'$'}3")" = 1 ]
                [ ! -L "${'$'}3" ]
                printf '%s\n' "${'$'}0" > '${called.path}'
                exit "${'$'}(cat "${'$'}3")"
            """.trimIndent() + "\n")
            Files.setPosixFilePermissions(toPath(), PosixFilePermissions.fromString("rwx------"))
        }
        val recovery = File(staging, "recovery.sh").apply {
            writeText("0\n")
            Files.setPosixFilePermissions(toPath(), PosixFilePermissions.fromString("rw-------"))
        }
        val attempt = UUID.randomUUID().toString()
        fun script() = serverOperationArmScript(staging.path, attempt, hash(runtime), hash(recovery))
        fun run(script: String): Pair<Int, String> {
            val process = ProcessBuilder("bash", "-c", script).directory(root).redirectErrorStream(true).start()
            if (!process.waitFor(15, TimeUnit.SECONDS)) {
                process.destroyForcibly()
                fail("arming script timed out")
            }
            return process.exitValue() to process.inputStream.bufferedReader().readText()
        }
        override fun close() { root.deleteRecursively() }
    }

    @Test fun `checked private copies have the supervisor owner and are removed after success`() = Host().use { host ->
        val runtimeOwner = Files.getAttribute(host.runtime.toPath(), "unix:uid")
        val recoveryOwner = Files.getAttribute(host.recovery.toPath(), "unix:uid")
        val result = host.run(host.script())
        assertEquals(result.second, 0, result.first)
        assertTrue(host.called.isFile)
        val copiedRuntime = File(host.called.readText().trim())
        assertNotEquals(host.runtime, copiedRuntime)
        assertFalse("private bootstrap must be removed", copiedRuntime.parentFile.exists())
        assertEquals(runtimeOwner, Files.getAttribute(host.runtime.toPath(), "unix:uid"))
        assertEquals(recoveryOwner, Files.getAttribute(host.recovery.toPath(), "unix:uid"))
        assertFalse(File(host.root, "unexpected").exists())
    }

    @Test fun `modified runtime or callback never executes`() {
        for (changeRuntime in listOf(true, false)) Host().use { host ->
            val script = host.script()
            (if (changeRuntime) host.runtime else host.recovery).appendText("changed\n")
            val result = host.run(script)
            assertNotEquals(result.second, 0, result.first)
            assertFalse(host.called.exists())
            assertTrue(result.second.contains("не прошли проверку"))
        }
    }

    @Test fun `symlinks and multiple hard links are rejected before execution`() {
        for (changeRuntime in listOf(true, false)) for (symlink in listOf(true, false)) Host().use { host ->
            val script = host.script()
            val source = if (changeRuntime) host.runtime else host.recovery
            val original = File(host.root, "original")
            Files.move(source.toPath(), original.toPath())
            if (symlink) Files.createSymbolicLink(source.toPath(), original.toPath())
            else Files.createLink(source.toPath(), original.toPath())
            val result = host.run(script)
            assertNotEquals(result.second, 0, result.first)
            assertFalse(host.called.exists())
        }
    }

    @Test fun `failed supervisor preserves the failure and removes private copies`() = Host().use { host ->
        host.recovery.writeText("7\n")
        val result = host.run(host.script())
        assertEquals(result.second, 7, result.first)
        assertTrue(host.called.isFile)
        assertFalse(File(host.called.readText().trim()).parentFile.exists())
    }

    @Test fun `invalid attempt or digest is rejected before creating shell code`() {
        val digest = "0".repeat(64)
        val attempt = UUID.randomUUID().toString()
        assertThrows(IllegalArgumentException::class.java) {
            serverOperationArmScript("/tmp/uploads", "'; exit 0", digest, digest)
        }
        for (invalid in listOf("", "0".repeat(63), "'; exit 0")) {
            assertThrows(IllegalArgumentException::class.java) {
                serverOperationArmScript("/tmp/uploads", attempt, invalid, digest)
            }
            assertThrows(IllegalArgumentException::class.java) {
                serverOperationArmScript("/tmp/uploads", attempt, digest, invalid)
            }
        }
    }

    companion object {
        private fun hash(file: File) = MessageDigest.getInstance("SHA-256")
            .digest(file.readBytes()).joinToString("") { "%02x".format(it) }
    }
}

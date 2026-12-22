package com.wdtt.plus.ui

import java.io.File
import java.nio.file.Files
import java.nio.file.StandardCopyOption
import java.nio.file.attribute.PosixFilePermissions
import java.util.UUID
import java.util.concurrent.TimeUnit
import org.junit.Assert.*
import org.junit.Test

class ServerOperationTest {
    @Test fun `abandoned prepared copy recovers without the application`() {
        val root = Files.createTempDirectory("wdtt-android-operation-").toFile()
        val repository = listOf(File(".."), File(".")).first { File(it, "server-update").isDirectory }
        val source = File(root, "server-operation")
        val tools = File(root, "tools").apply { mkdir() }
        File(tools, "python3").apply { writeText("#!/bin/sh\nexit 127\n"); setExecutable(true) }
        val active = File(root, "active").apply { writeText("yes") }
        val paths = ServerUpdatePaths(
            backup = File(root, "backup").path, config = File(root, "config").path,
            binary = File(root, "server").path, unit = File(root, "unit").path,
            lock = File(root, "lock").path, ownership = File(root, "ownership").path,
            manualTransaction = File(root, "transaction").path,
        )
        File(paths.config).mkdir()
        File(paths.config, "passwords.json").writeText("synthetic-database")
        File(paths.config, "wg-keys.dat").writeText("synthetic-key")
        File(paths.binary).apply { writeText("#!/bin/sh\necho 19\n"); setExecutable(true) }
        File(paths.unit).writeText("# Managed by WDTT Plus Android deploy\n# WDTT deploy compatibility: 1\nExecStart=/usr/local/bin/wdtt-server -config-dir /etc/wdtt\n")
        File(tools, "systemctl").apply {
            writeText("""
                #!/bin/bash
                case "${'$'}1" in
                  is-active) [ -f '${active.path}' ] ;;
                  is-enabled) exit 0 ;;
                  stop) rm -f '${active.path}' ;;
                  start|restart) touch '${active.path}' ;;
                  *) exit 0 ;;
                esac
            """.trimIndent() + "\n")
            setExecutable(true)
        }
        fun run(vararg command: String, timeoutSeconds: Long = 20): String {
            val builder = ProcessBuilder(*command).redirectErrorStream(true)
            builder.environment()["PATH"] = tools.path + ":" + System.getenv("PATH")
            val process = builder.start()
            assertTrue("process timed out", process.waitFor(timeoutSeconds, TimeUnit.SECONDS))
            val output = process.inputStream.bufferedReader().readText()
            assertEquals(output, 0, process.exitValue())
            return output
        }
        val attempt = UUID.randomUUID().toString()
        val recovery = File(root, "recovery.sh").apply { writeText(serverOperationRecoveryScript(attempt, paths)); Files.setPosixFilePermissions(toPath(), PosixFilePermissions.fromString("rw-------")) }
        val prepare = File(root, "prepare.sh").apply { writeText(prepareServerUpdateRollbackScript(paths, attempt)); Files.setPosixFilePermissions(toPath(), PosixFilePermissions.fromString("rw-------")) }
        val operation = arrayOf(source.canonicalPath, "--test-root", root.path)
        try {
            run("go", "build", "-buildvcs=false", "-trimpath", "-o", source.path,
                File(repository, "server-update").canonicalPath, timeoutSeconds = 120)
            run(*operation, "arm", attempt, recovery.path)
            assertTrue(run(*operation, "step", attempt, prepare.path).contains("WDTT_UPDATE_BACKUP=ready"))
            assertFalse(active.exists())
            val state = File(root, "var/lib/wdtt-server-installer/update-runtime/$attempt/state.json")
            // Model a vanished client; no recovery request is made by this test.
            val expired = File(state.parentFile, "fixture-expired").apply {
                writeText(state.readText().replace(Regex("\"heartbeat\":\\s*[0-9.]+"), "\"heartbeat\":0"))
                Files.setPosixFilePermissions(toPath(), PosixFilePermissions.fromString("rw-------"))
            }
            Files.move(expired.toPath(), state.toPath(), StandardCopyOption.ATOMIC_MOVE, StandardCopyOption.REPLACE_EXISTING)
            val deadline = System.nanoTime() + TimeUnit.SECONDS.toNanos(12)
            while (!active.exists() && System.nanoTime() < deadline) Thread.sleep(25)
            assertTrue("server must restart without any client", active.exists())
            while (File(paths.backup).exists() && System.nanoTime() < deadline) Thread.sleep(25)
            assertFalse("old journal must not block a later update", File(paths.backup).exists())
            assertEquals("synthetic-key", File(paths.config, "wg-keys.dat").readText())
            assertEquals("synthetic-database", File(paths.config, "passwords.json").readText())
        } finally {
            runCatching { run(*operation, "recover", attempt) }
            root.deleteRecursively()
        }
    }
}

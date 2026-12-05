package com.wdtt.plus.ui

import java.io.File
import java.nio.file.Files
import org.junit.Assert.*
import org.junit.Test

class ServerInstallationProbeTest {
    private class Fixture : AutoCloseable {
        val root = Files.createTempDirectory("wdtt-install-probe-").toFile()
        fun file(path: String) = File(root, path.trimStart('/'))
        fun write(path: String, text: String) = file(path).apply { parentFile.mkdirs(); writeText(text) }
        fun emptyConfig(outbound: Boolean = false) {
            val paths = if (outbound) listOf("etc/wdtt", "etc/wdtt/outbound") else listOf("etc/wdtt")
            for (path in paths) {
                val directory = file(path).apply { mkdirs() }
                // Model the protected historical layout, independently of the
                // developer machine's umask (which can create writable dirs).
                Files.setPosixFilePermissions(directory.toPath(), java.nio.file.attribute.PosixFilePermissions.fromString("rwx------"))
            }
        }

        init {
            write("bin/systemctl", "#!/bin/sh\nprintf 'inactive\\n'\nexit 3\n").setExecutable(true)
            write("bin/curl", "#!/bin/sh\nprintf '203.0.113.42\\n'\n").setExecutable(true)
            for (name in listOf("ip", "iptables", "wg", "getent")) {
                write("bin/$name", "#!/bin/sh\nexit 1\n").setExecutable(true)
            }
            for (name in listOf("install", "mkdir", "rm", "rmdir", "chmod", "mv", "cp", "kill", "pkill", "apt-get", "dnf", "yum")) {
                write("bin/$name", """
                    #!/bin/sh
                    printf '%s\n' "${'$'}0 ${'$'}*" >>"${'$'}WDTT_FIXTURE_ROOT/mutation-attempt"
                    exit 97
                """.trimIndent() + "\n").setExecutable(true)
            }
        }

        fun run(script: String, env: Map<String, String> = emptyMap()): Pair<Int, String> {
            val process = ProcessBuilder("bash", "-c", script).directory(root).redirectErrorStream(true).apply {
                environment()["PATH"] = file("bin").path + ":" + System.getenv("PATH")
                environment()["WDTT_FIXTURE_ROOT"] = root.path
                environment().putAll(env)
            }.start()
            val output = process.inputStream.bufferedReader().use { it.readText() }
            return process.waitFor() to output
        }

        fun snapshot(): Map<String, String> = Files.walk(root.toPath()).use { paths ->
            paths.filter { it != root.toPath() }.toList().associate { path ->
                val name = root.toPath().relativize(path).toString()
                val value = when {
                    Files.isSymbolicLink(path) -> "link:" + Files.readSymbolicLink(path)
                    Files.isDirectory(path) -> "dir:" + Files.getPosixFilePermissions(path)
                    else -> "file:" + Files.getPosixFilePermissions(path) + ":" + Files.readAllBytes(path).toList()
                }
                name to value
            }
        }

        override fun close() { root.deleteRecursively() }
    }

    private fun deployFunctions(f: Fixture): String {
        val asset = sequenceOf(File("src/main/assets/deploy.sh"), File("app/src/main/assets/deploy.sh"))
            .first(File::isFile).readText().substringBeforeLast("\nmain \"${'$'}@\"")
        val paths = listOf("/etc/wdtt", "/etc/systemd/system/wdtt.service", "/usr/local/bin/wdtt-server",
            "/var/lib/wdtt-server-installer", "/var/log/wdtt-install.log")
        return paths.fold(asset) { text, path -> text.replace(path, f.root.path + path) } +
            "\ndie() { printf '%s\\n' \"${'$'}*\"; exit 2; }\nvalidate_deploy_data_mode\n"
    }

    private fun assertState(f: Fixture, blocked: Boolean) {
        val before = f.snapshot()
        val probe = f.run(serverInstallationTraceProbeScript(f.root.path))
        assertEquals(probe.second, 0, probe.first)
        validateExistingInstallProbe(probe.second + "\nWDTT_UPDATE_BACKUP_STATUS=none\n")
        val expectedOwner = if (blocked) DeploymentOwnership.UnknownExisting else DeploymentOwnership.NoInstall
        assertEquals(probe.second, expectedOwner, deploymentOwnershipFromProbe(probe.second))
        val hasTrace = existingInstallTraceExists(probe.second)
        assertEquals(blocked, hasTrace)
        assertEquals(if (blocked) null else ServerSetupKind.FRESH, classifyFirstServerSetup(hasTrace, expectedOwner, false))
        val deployment = f.run(deployFunctions(f), mapOf("WDTT_INSTALL_MODE" to "fresh", "WDTT_PRESERVE_DATA" to "0"))
        assertEquals(deployment.second, !blocked, deployment.first == 0)
        assertEquals("inspection/validation changed the fixture", before, f.snapshot())
    }

    @Test fun `fresh installation accepts only absent or exact empty historical config layout`() {
        for (path in listOf(null, "etc/wdtt", "etc/wdtt/outbound")) Fixture().use { f ->
            path?.let { f.emptyConfig(outbound = it.endsWith("/outbound")) }
            assertState(f, blocked = false)
        }
    }

    @Test fun `any config file or unexpected directory blocks fresh installation without changes`() {
        for (path in listOf("passwords.json", "wg-keys.dat", "operator.conf", ".hidden", "outbound",
            "outbound/operator.conf", "outbound/.hidden", "outbound/passwords.json")) Fixture().use { f ->
            f.write("etc/wdtt/$path", "synthetic-data")
            // An unclassified file layout, independent of the build process's umask.
            Files.setPosixFilePermissions(f.file("etc/wdtt").toPath(), java.nio.file.attribute.PosixFilePermissions.fromString("rwxr-xr-x"))
            assertState(f, blocked = true)
        }
        for (path in listOf("etc/wdtt/operator", "etc/wdtt/outbound/nested")) Fixture().use { f ->
            f.file(path).mkdirs()
            assertState(f, blocked = true)
        }
    }

    @Test fun `config and outbound links including dangling and empty targets block fresh installation`() {
        for (path in listOf("etc/wdtt", "etc/wdtt/outbound", "etc/wdtt/outbound/operator")) {
            for (targetExists in listOf(false, true)) Fixture().use { f ->
                val target = f.file("outside")
                if (targetExists) target.mkdirs()
                val link = f.file(path).apply { parentFile.mkdirs() }
                Files.createSymbolicLink(link.toPath(), target.toPath())
                assertState(f, blocked = true)
            }
        }
    }

    @Test fun `new data appearing after a clean probe is rejected before deployment`() = Fixture().use { f ->
        f.emptyConfig(outbound = true)
        assertState(f, blocked = false)
        f.write("etc/wdtt/passwords.json", "synthetic-data-arrived-after-probe")
        assertState(f, blocked = true)
    }

    @Test fun `writable or foreign owned empty directories never qualify for fresh installation`() {
        for (path in listOf("etc/wdtt", "etc/wdtt/outbound")) Fixture().use { f ->
            f.emptyConfig(outbound = path.endsWith("/outbound"))
            Files.setPosixFilePermissions(f.file(path).toPath(), java.nio.file.attribute.PosixFilePermissions.fromString("rwxrwxrwx"))
            assertState(f, blocked = true)
        }
        Fixture().use { f ->
            f.emptyConfig(outbound = true)
            f.write("bin/stat", """
                #!/bin/sh
                if [ "${'$'}1" = -c ] && [ "${'$'}2" = %u ]; then printf '4294967294\n'; else exec /usr/bin/stat "${'$'}@"; fi
            """.trimIndent() + "\n").setExecutable(true)
            assertState(f, blocked = true)
        }
    }

    @Test fun `failed directory listing never establishes an empty config`() = Fixture().use { f ->
        f.emptyConfig(outbound = true)
        for (script in listOf(
            serverInstallationFileHelpers() + "\nfind() { return 1; }\n" +
                "if wdtt_config_state_present '${f.file("etc/wdtt").path}'; then echo BLOCKED; fi\n",
            deployFunctions(f).replace("validate_deploy_data_mode\n", "find() { return 1; }\nvalidate_deploy_data_mode\n"),
        )) {
            val result = f.run(script, mapOf("WDTT_INSTALL_MODE" to "fresh"))
            assertTrue(result.second, result.first != 0 || result.second.contains("BLOCKED"))
        }
    }

    @Test fun `dangling service and binary links cannot be overwritten by fresh deployment`() {
        for (path in listOf("etc/systemd/system/wdtt.service", "usr/local/bin/wdtt-server")) Fixture().use { f ->
            val link = f.file(path).apply { parentFile.mkdirs() }
            Files.createSymbolicLink(link.toPath(), f.file("missing").toPath())
            assertState(f, blocked = true)
        }
    }

    @Test fun `outbound status in every mode leaves clean and configured filesystems unchanged`() {
        for (mode in listOf(null, "direct", "warp_free", "imported_wg", "wireguard_vps", "tun_interface", "external_proxy")) Fixture().use { f ->
            if (mode != null) {
                f.write("etc/wdtt/outbound.json", """{"outboundMode":"$mode"}""")
                f.write("etc/wdtt/operator.conf", "synthetic-data")
            }
            val before = f.snapshot()
            val script = listOf("/etc/wdtt", "/proc/sys/net", "/sys/class/net").fold(outboundStatusScript()) { text, path ->
                text.replace(path, f.root.path + path)
            }
            val result = f.run(script)
            assertEquals(result.second, 0, result.first)
            assertTrue(result.second, result.second.contains("Текущий выход TARVIS:"))
            assertEquals("status modified mode $mode", before, f.snapshot())
            assertFalse(f.file("mutation-attempt").exists())
        }
    }
}

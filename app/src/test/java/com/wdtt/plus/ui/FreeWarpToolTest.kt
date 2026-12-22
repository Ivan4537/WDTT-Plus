package com.wdtt.plus.ui

import org.junit.Assert.*
import org.junit.Assume.assumeTrue
import org.junit.Test
import java.io.File
import java.nio.file.Files
import java.nio.file.attribute.PosixFilePermissions
import java.security.MessageDigest

class FreeWarpToolTest {
    private val profile = """
        [Interface]
        PrivateKey = AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA=
        Address = 172.16.0.2/32, 2606:4700::1234/128
        [Peer]
        PublicKey = BBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBB=
        AllowedIPs = 0.0.0.0/0, ::/0
        Endpoint = 162.159.192.1:2408
        PersistentKeepalive = 25
    """.trimIndent() + "\n"

    private fun hash(file: File) = MessageDigest.getInstance("SHA-256").digest(file.readBytes())
        .joinToString("") { "%02x".format(it) }

    private fun mock(file: File, body: String) = file.apply {
        parentFile?.mkdirs()
        writeText("#!/bin/sh\n" + body.trimIndent() + "\n")
        assertTrue(setExecutable(true))
    }

    private inner class Fixture(val root: File) {
        val state = File(root, "state").apply { mkdir() }
        val binary = File(root, "bin/wgcf")
        val calls = File(root, "calls")
        val account = File(state, "wgcf-account.toml")
        val raw = File(state, "wgcf-profile.raw.conf").apply { writeText(profile) }
        val source = File(root, "source.conf").apply { writeText(profile) }
        val metadata = File(root, "release.json")
        val candidate = mock(File(root, "candidate"), program("new"))
        val baseline = mock(File(root, "baseline"), program("baseline"))
        val checksums = File(root, "checksums.txt")
        var version = "9.8.7"

        fun program(label: String) = """
            echo '$label'"|${'$'}*" >>"${'$'}MOCK_CALLS"
            case "${'$'}1" in
              register) echo '--accept-tos --name --model'; exit 0;;
              generate) echo '--profile --keepalive'; exit 0;;
              status) exit 0;;
            esac
            [ "${'$'}1" = --config ] || exit 99
            case "${'$'}3" in
              status) echo '403 Forbidden'; exit 2;;
              generate)
                if [ '${label}' = new ] && [ "${'$'}{MOCK_GENERATE_FAILURE:-0}" = 1 ]; then
                  echo 'i/o timeout; PrivateKey = never-print-this-secret'; exit 2
                fi
                cp "${'$'}MOCK_SOURCE" "${'$'}5"
                ;;
              *) exit 99;;
            esac
        """.trimIndent()

        fun release(extra: String = "") {
            metadata.writeText("""{"tag_name":"v$version","draft":false,"prerelease":false$extra}""")
            checksums.writeText("${hash(candidate)}  wgcf_${version}_linux_amd64\n")
        }

        init {
            mock(binary, program("old"))
            account.writeText("device_id = 'saved-account'\n")
            release()
            mock(File(root, "curl"), """
                output=; url=
                while [ "${'$'}#" -gt 0 ]; do
                  case "${'$'}1" in
                    -o) output="${'$'}2"; shift;;
                    https://*) url="${'$'}1";;
                  esac
                  shift
                done
                printf 'curl|%s\n' "${'$'}url" >>"${'$'}MOCK_CALLS"
                case "${'$'}url" in
                  *api.github.com*)
                    [ "${'$'}{MOCK_API_FAILURE:-0}" != 1 ] || exit 22
                    cp "${'$'}MOCK_METADATA" "${'$'}output";;
                  *checksums.txt) cp "${'$'}MOCK_CHECKSUMS" "${'$'}output";;
                  *v9.8.6/*) cp "${'$'}MOCK_BASELINE" "${'$'}output";;
                  *) cp "${'$'}MOCK_CANDIDATE" "${'$'}output"
                    [ "${'$'}{MOCK_CORRUPT:-0}" != 1 ] || echo corruption >>"${'$'}output";;
                esac
            """)
        }

        fun run(extra: Map<String, String> = emptyMap(), pinned: Boolean = false): Pair<Int, String> {
            val functions = wgcfToolManagementScript()
                .replace("/usr/local/bin/wgcf", binary.absolutePath)
                .replace("/etc/wdtt-plus/warp", state.absolutePath)
            val overrides = if (pinned) "" else """
                WGCF_BASELINE_VERSION=9.8.6
                WGCF_BASELINE_URL=https://github.com/ViRb3/wgcf/releases/download/v9.8.6/wgcf_9.8.6_linux_amd64
                WGCF_BASELINE_SHA256=${hash(baseline)}
            """.trimIndent()
            val process = ProcessBuilder("sh", "-c", "set -eu\n$functions\n$overrides\nwdtt_install_or_update_wgcf").apply {
                directory(root)
                environment().putAll(mapOf(
                    "PATH" to root.absolutePath + File.pathSeparator + System.getenv("PATH"),
                    "MOCK_CALLS" to calls.absolutePath,
                    "MOCK_SOURCE" to source.absolutePath,
                    "MOCK_METADATA" to metadata.absolutePath,
                    "MOCK_CHECKSUMS" to checksums.absolutePath,
                    "MOCK_CANDIDATE" to candidate.absolutePath,
                    "MOCK_BASELINE" to baseline.absolutePath,
                ) + extra)
            }.redirectErrorStream(true).start()
            val output = process.inputStream.bufferedReader().use { it.readText() }
            return process.waitFor() to output
        }

        fun assertPreserved(old: String) {
            assertEquals(old, binary.readText())
            assertEquals("device_id = 'saved-account'\n", account.readText())
            assertEquals(profile, raw.readText())
            assertFalse(state.listFiles().orEmpty().any { it.name.startsWith("tool.") })
        }
    }

    private fun fixture(block: (Fixture) -> Unit) {
        val root = Files.createTempDirectory("warp-tool-test-").toFile()
        try { block(Fixture(root)) } finally { root.deleteRecursively() }
    }

    @Test fun update_checksActualGenerationBeforeReplacementAndPreservesSavedAccount() = fixture { f ->
        val (status, output) = f.run()
        assertEquals(output, 0, status)
        assertEquals(f.candidate.readText(), f.binary.readText())
        f.assertPreserved(f.candidate.readText())
        assertTrue(f.calls.readText().contains("new|--config ${f.account.absolutePath} generate --profile"))
        assertTrue("--keepalive=25" in f.calls.readText())
        assertFalse(f.calls.readText().contains("${f.account.absolutePath} status"))
        assertEquals(f.version, File(f.state, "wgcf-version").readText().trim())
        assertEquals(hash(f.candidate), File(f.state, "wgcf-sha256").readText().trim())
        assertEquals(PosixFilePermissions.fromString("rwx------"), Files.getPosixFilePermissions(f.binary.toPath()))
    }

    @Test fun repeatedUpdate_rechecksChecksumWithoutDownloadingOrReplacingSameBinary() = fixture { f ->
        assertEquals(0, f.run().first)
        f.calls.writeText("")
        val attributes = Files.readAttributes(f.binary.toPath(), java.nio.file.attribute.BasicFileAttributes::class.java)
        val (status, output) = f.run()
        assertEquals(output, 0, status)
        assertEquals(attributes.fileKey(), Files.readAttributes(f.binary.toPath(), java.nio.file.attribute.BasicFileAttributes::class.java).fileKey())
        assertTrue("checksums.txt" in f.calls.readText())
        assertFalse(f.calls.readLines().any { it.startsWith("curl|") && it.endsWith("linux_amd64") })
    }

    @Test fun candidateNetworkFailure_preservesInstalledVersionMetadataAndCredentials() = fixture { f ->
        val old = f.binary.readText()
        File(f.state, "wgcf-version").writeText("old-version\n")
        val (status, output) = f.run(mapOf("MOCK_GENERATE_FAILURE" to "1"))
        assertEquals(output, 2, status)
        f.assertPreserved(old)
        assertEquals("old-version\n", File(f.state, "wgcf-version").readText())
        assertTrue("WDTT_ERROR=warp_wgcf_update_check_failed" in output)
        assertFalse("never-print-this-secret" in output)
    }

    @Test fun unsafeGeneratedProfile_preventsCandidateInstallation() {
        for (invalid in listOf(
            profile + "PostUp = touch /tmp/unexpected\n",
            profile.replace("172.16.0.2/32, ", ""),
            profile.replace("172.16.0.2/32", "999.16.0.2/32"),
            profile.replace("2408", "70000"),
            profile.replace("AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA=", "short-private-key"),
            profile + "[Peer]\nPublicKey = repeated\n",
        )) fixture { f ->
            val old = f.binary.readText()
            f.source.writeText(invalid)
            val (status, output) = f.run()
            assertEquals(output, 2, status)
            f.assertPreserved(old)
            assertTrue("warp_wgcf_update_check_failed" in output)
        }
    }

    @Test fun unavailableGithub_keepsCompatibleInstalledTool() = fixture { f ->
        val old = f.binary.readText()
        val (status, output) = f.run(mapOf("MOCK_API_FAILURE" to "1"))
        assertEquals(output, 0, status)
        f.assertPreserved(old)
        assertTrue("Свежий выпуск wgcf сейчас не проверен" in output)
    }

    @Test fun firstInstallation_withoutGithubApiUsesVerifiedPinnedFallback() = fixture { f ->
        f.binary.delete()
        f.account.delete()
        val (status, output) = f.run(mapOf("MOCK_API_FAILURE" to "1"))
        assertEquals(output, 0, status)
        assertEquals(f.baseline.readText(), f.binary.readText())
        assertEquals("9.8.6", File(f.state, "wgcf-version").readText().trim())
        assertFalse(f.account.exists())
    }

    @Test fun invalidReleaseOrChecksum_neverReplacesWorkingBinary() {
        for (scenario in listOf("draft", "prerelease", "tag", "duplicate", "corruption", "checksum")) fixture { f ->
            val old = f.binary.readText()
            when (scenario) {
                "draft" -> f.metadata.writeText(f.metadata.readText().replace("\"draft\":false", "\"draft\":true"))
                "prerelease" -> f.metadata.writeText(f.metadata.readText().replace("\"prerelease\":false", "\"prerelease\":true"))
                "tag" -> f.metadata.writeText(f.metadata.readText().replace("v9.8.7", "v9.8.7-beta"))
                "duplicate" -> f.checksums.appendText(f.checksums.readText())
                "checksum" -> f.checksums.writeText("invalid-hash  wgcf_9.8.7_linux_amd64\n")
            }
            val (status, output) = f.run(if (scenario == "corruption") mapOf("MOCK_CORRUPT" to "1") else emptyMap())
            assertEquals("$scenario: $output", 0, status)
            f.assertPreserved(old)
            assertFalse(f.calls.readLines().any { it.startsWith("new|") && "--config" in it })
        }
    }

    @Test fun failedAtomicReplacement_retainsOldBinaryAndMetadata() = fixture { f ->
        val old = f.binary.readText()
        mock(File(f.root, "mv"), "exit 1")
        val (status, output) = f.run()
        assertEquals(output, 2, status)
        assertTrue("warp_wgcf_install_failed" in output)
        f.assertPreserved(old)
    }

    @Test fun pinnedRelease_rejectsDifferentHashEvenIfDownloadedChecksumAgrees() = fixture { f ->
        val old = f.binary.readText()
        f.version = WGCF_VERSION
        f.release()
        val (status, output) = f.run(pinned = true)
        assertEquals(output, 0, status)
        f.assertPreserved(old)
        assertFalse(f.calls.readLines().any { it.startsWith("new|") })
    }

    @Test fun realPinnedRelease_passesOurInstallerWithoutCloudflareRequests() = fixture { f ->
        val path = System.getenv("WDTT_WGCF_TEST_VERIFIED_BINARY")
        assumeTrue("Optional offline acceptance of the separately downloaded release", !path.isNullOrBlank())
        val actual = File(path!!)
        assertEquals(WGCF_LINUX_AMD64_SHA256, hash(actual))
        f.candidate.writeBytes(actual.readBytes())
        f.version = WGCF_VERSION
        f.release()
        f.binary.delete()
        f.account.delete()
        val (status, output) = f.run(pinned = true)
        assertEquals(output, 0, status)
        assertEquals(WGCF_LINUX_AMD64_SHA256, hash(f.binary))
        assertFalse(f.calls.readLines().any { "|--config" in it })
    }
}

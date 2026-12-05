package com.wdtt.plus

import java.nio.file.Files
import java.util.zip.ZipEntry
import java.util.zip.ZipOutputStream
import org.junit.Assert.*
import org.junit.Test

class InstalledApkDiagnosticsTest {
    private fun withApk(abis: List<String>, check: (String) -> Unit) {
        val file = Files.createTempFile("wdtt-diag-apk", ".zip").toFile()
        try {
            ZipOutputStream(file.outputStream()).use { zip ->
                for (abi in abis) {
                    zip.putNextEntry(ZipEntry("lib/$abi/libclient.so"))
                    zip.closeEntry()
                }
                zip.putNextEntry(ZipEntry("assets/not-an-abi/libclient.so"))
                zip.closeEntry()
            }
            check(file.absolutePath)
        } finally { file.delete() }
    }

    @Test fun distinguishesSingleAbiAndUniversalByApkContents() {
        for (abi in listOf("arm64-v8a", "armeabi-v7a", "x86_64")) {
            withApk(listOf(abi)) { assertEquals(abi, installedApkAbiSummary(listOf(it))) }
        }
        withApk(listOf("x86_64", "arm64-v8a", "armeabi-v7a")) {
            assertTrue(installedApkAbiSummary(listOf(it)).startsWith("universal"))
        }
    }

    @Test fun missingNativeLibraryIsUnknownRatherThanPhoneAbi() {
        withApk(emptyList()) { assertTrue(installedApkAbiSummary(listOf(it)).startsWith("не определён")) }
        assertTrue(installedApkAbiSummary(listOf("/missing/wdtt.apk")).startsWith("не определён"))
    }
}

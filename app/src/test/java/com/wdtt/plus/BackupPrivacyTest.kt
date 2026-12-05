package com.wdtt.plus

import java.io.File
import javax.xml.parsers.DocumentBuilderFactory
import org.junit.Assert.*
import org.junit.Test
import org.w3c.dom.Element

class BackupPrivacyTest {
    @Test fun systemBackupAndDeviceTransferExcludeLocalCredentialsAndProfiles() {
        val main = generateSequence(File(requireNotNull(System.getProperty("user.dir")))) { it.parentFile }
            .map { File(it, "app/src/main") }.first { File(it, "AndroidManifest.xml").isFile }
        val factory = DocumentBuilderFactory.newInstance().apply { isNamespaceAware = true }
        val app = factory.newDocumentBuilder().parse(File(main, "AndroidManifest.xml"))
            .getElementsByTagName("application").item(0) as Element
        val android = "http://schemas.android.com/apk/res/android"
        assertEquals("false", app.getAttributeNS(android, "allowBackup"))
        val resource = app.getAttributeNS(android, "dataExtractionRules")
        assertTrue(resource.startsWith("@xml/"))
        val rules = factory.newDocumentBuilder().parse(File(main, "res/${resource.removePrefix("@")}.xml"))
        val domains = setOf("root", "file", "database", "sharedpref", "external",
            "device_root", "device_file", "device_database", "device_sharedpref")
        for (mode in listOf("cloud-backup", "device-transfer")) {
            val sections = rules.getElementsByTagName(mode)
            assertEquals(mode, 1, sections.length)
            val section = sections.item(0) as Element
            assertEquals(mode, 0, section.getElementsByTagName("include").length)
            val exclusions = section.getElementsByTagName("exclude")
            val excluded = (0 until exclusions.length).map { exclusions.item(it) as Element }
                .filter { it.getAttribute("path") == "." }.map { it.getAttribute("domain") }.toSet()
            assertEquals(mode, domains, excluded)
        }
    }
}

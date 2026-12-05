package com.wdtt.plus

import org.json.JSONArray
import org.junit.Assert.*
import org.junit.Test
import java.io.File

/** The very same corpus is consumed by WDTTPlus.Protocol.Tests on .NET. */
class WindowsLinkGoldenTest {
    @Test fun connectionLinksMatchSharedV1Corpus() {
        val source = generateSequence(File(requireNotNull(System.getProperty("user.dir")))) { it.parentFile }
            .map { File(it, "windows/contracts/links-v1.json") }
            .firstOrNull { it.isFile }
            ?: error("Shared Windows/Android link corpus missing")
        val cases = JSONArray(source.readText())
        repeat(cases.length()) { index ->
            val item = cases.getJSONObject(index)
            val id = item.getString("id")
            val result = WdttDeepLink.parse(item.getString("input"))
            if (!item.getBoolean("valid")) assertNull(id, result)
            else {
                assertNotNull(id, result)
                assertEquals(id, item.getString("host"), result!!.host)
                assertEquals(id, item.getString("hashes"), result.hashes)
                assertEquals(id, item.getString("name"), result.profileName)
                assertEquals(id, item.getInt("maxWorkers"), result.maxWorkers)
            }
        }
    }
}

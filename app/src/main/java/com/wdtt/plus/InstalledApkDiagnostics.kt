package com.wdtt.plus

import java.util.zip.ZipFile

internal fun installedApkAbiSummary(paths: List<String>): String = runCatching {
    val abis = paths.flatMap { path ->
        ZipFile(path).use { apk ->
            apk.entries().asSequence().mapNotNull { entry ->
                Regex("^lib/([^/]+)/libclient\\.so$").matchEntire(entry.name)?.groupValues?.get(1)
            }.toList()
        }
    }.toSet()
    when {
        abis.isEmpty() -> "не определён: libclient.so в APK не найдена"
        abis.size == 1 -> abis.single()
        abis == setOf("arm64-v8a", "armeabi-v7a", "x86_64") -> "universal (arm64-v8a, armeabi-v7a, x86_64)"
        else -> "набор ABI: ${abis.sorted().joinToString()}"
    }
}.getOrDefault("не определён: APK недоступен для чтения")

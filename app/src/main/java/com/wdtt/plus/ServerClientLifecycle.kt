package com.wdtt.plus

internal fun isServerClientExpired(expiresAt: Long, now: Long): Boolean =
    expiresAt > 0 && expiresAt <= now

internal fun isServerClientCleanable(expiresAt: Long, purgeAfter: Long, now: Long): Boolean =
    isServerClientExpired(expiresAt, now) &&
        (purgeAfter == 0L || maxOf(expiresAt, purgeAfter) <= now)

internal fun shouldKeepServerClientRecord(expiresAt: Long, purgeAfter: Long, cutoff: Long): Boolean =
    expiresAt >= 0 && (expiresAt == 0L || purgeAfter == 0L || maxOf(expiresAt, purgeAfter) > cutoff)

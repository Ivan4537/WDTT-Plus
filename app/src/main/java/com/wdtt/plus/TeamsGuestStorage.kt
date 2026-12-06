package com.wdtt.plus

import android.content.Context
import android.util.AtomicFile
import java.io.File
import java.security.MessageDigest
import java.security.SecureRandom
import java.util.Base64

/** Local guest credentials only. Never exported, backed up or sent to a server. */
internal object TeamsGuestStorage {
    data class Access(val path: String, val key: String)

    private fun directory(context: Context, identity: String): File {
        val digest = MessageDigest.getInstance("SHA-256").digest(identity.toByteArray())
            .joinToString("") { "%02x".format(it) }
        return File(context.noBackupFilesDir, "teams-$digest")
    }

    @Synchronized fun access(context: Context, identity: String): Access {
        val dir = directory(context, identity)
        check(dir.isDirectory || dir.mkdirs())
        val keyFile = AtomicFile(File(dir, "key.enc"))
        val secure = SecureStringStore(context)
        val encoded = if (keyFile.baseFile.exists()) {
            checkNotNull(secure.decrypt(keyFile.openRead().use { it.readBytes().toString(Charsets.UTF_8) }))
        } else {
            val key = Base64.getUrlEncoder().withoutPadding()
                .encodeToString(ByteArray(32).also { SecureRandom().nextBytes(it) })
            val output = keyFile.startWrite()
            try {
                output.write(secure.encrypt(key).toByteArray())
                keyFile.finishWrite(output)
            } catch (e: Exception) { keyFile.failWrite(output); throw e }
            key
        }
        return Access(File(dir, "guest.enc").absolutePath, encoded)
    }

    @Synchronized fun erase(context: Context, identity: String) {
        check(directory(context, identity).let { !it.exists() || it.deleteRecursively() })
    }
}

package com.wdtt.plus.vk

import android.content.Context
import android.security.keystore.KeyGenParameterSpec
import android.security.keystore.KeyProperties
import android.util.AtomicFile
import java.io.File
import java.security.KeyStore
import javax.crypto.Cipher
import javax.crypto.KeyGenerator
import javax.crypto.SecretKey
import javax.crypto.spec.GCMParameterSpec
import org.json.JSONObject

/** Only the profile's dedicated auth process accesses this encrypted, non-backed-up file. */
internal class VkAuthorizedStore(context: Context, profile: Int) {
    private val file = AtomicFile(File(context.noBackupFilesDir, "vk-authorized-$profile.enc"))
    private val alias = "wdtt.vk.authorized.$profile.v1"
    private fun key(createIfMissing: Boolean = true): SecretKey {
        val ks = KeyStore.getInstance("AndroidKeyStore").apply { load(null) }
        (ks.getKey(alias, null) as? SecretKey)?.let { return it }
        if (!createIfMissing) throw VkAuthorizedFailure("STORAGE_LOCKED")
        return KeyGenerator.getInstance(KeyProperties.KEY_ALGORITHM_AES, "AndroidKeyStore").apply {
            init(KeyGenParameterSpec.Builder(alias, KeyProperties.PURPOSE_ENCRYPT or KeyProperties.PURPOSE_DECRYPT)
                .setBlockModes(KeyProperties.BLOCK_MODE_GCM).setEncryptionPaddings(KeyProperties.ENCRYPTION_PADDING_NONE)
                .setKeySize(256).setRandomizedEncryptionRequired(true).build())
        }.generateKey()
    }

    fun load(readOnly: Boolean = false): JSONObject {
        val backup = File(file.baseFile.path + ".bak")
        if (!file.baseFile.exists() && !backup.exists()) return JSONObject()
        return try {
            // AtomicFile.openRead() may restore backups. A diagnostic read must
            // neither move files nor create missing Keystore material.
            val source = if (readOnly) (if (backup.exists()) backup else file.baseFile).inputStream()
                else file.openRead()
            val data = source.use { input ->
                val output = java.io.ByteArrayOutputStream()
                val buffer = ByteArray(4096)
                while (true) {
                    val n = input.read(buffer)
                    if (n < 0) break
                    require(output.size() + n <= 262_144)
                    output.write(buffer, 0, n)
                }
                val bytes = output.toByteArray()
                require(bytes.size in 30..262_144)
                bytes
            }
            require(data[0] == 1.toByte())
            val cipher = Cipher.getInstance("AES/GCM/NoPadding")
            cipher.init(Cipher.DECRYPT_MODE, key(createIfMissing = !readOnly), GCMParameterSpec(128, data.copyOfRange(1, 13)))
            JSONObject(cipher.doFinal(data.copyOfRange(13, data.size)).toString(Charsets.UTF_8))
        } catch (_: Exception) {
            // Never replace an unreadable operation ledger with an empty ledger.
            throw VkAuthorizedFailure("STORAGE_LOCKED")
        }
    }

    fun save(state: JSONObject) {
        val raw = state.toString().toByteArray(Charsets.UTF_8)
        require(raw.size <= 250_000)
        val cipher = Cipher.getInstance("AES/GCM/NoPadding")
        cipher.init(Cipher.ENCRYPT_MODE, key())
        val bytes = byteArrayOf(1) + cipher.iv + cipher.doFinal(raw)
        val out = file.startWrite()
        try {
            out.write(bytes)
            file.finishWrite(out)
        } catch (e: Exception) {
            file.failWrite(out)
            throw e
        }
    }
}

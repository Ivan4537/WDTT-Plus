package com.wdtt.plus.vk

import android.graphics.Bitmap
import android.graphics.BitmapFactory
import android.util.Base64
import java.io.ByteArrayOutputStream
import java.io.InputStream
import java.io.IOException
import java.net.URI
import java.util.concurrent.TimeUnit
import kotlin.coroutines.resume
import kotlin.coroutines.resumeWithException
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.suspendCancellableCoroutine
import kotlinx.coroutines.withContext
import okhttp3.Call
import okhttp3.Callback
import okhttp3.OkHttpClient
import okhttp3.Request
import okhttp3.Response
import org.json.JSONObject

/** Optional profile thumbnail: existing device Network, no credentials, redirects or polling. */
internal object VkAuthorizedAvatar {
    const val MAX_IMAGE_BYTES = 131_072
    const val MAX_THUMBNAIL_BYTES = 12_288

    fun photoUrl(result: JSONObject): String? {
        val user = result.optJSONArray("response")?.optJSONObject(0) ?: return null
        // Some official API responses omit has_photo even when photo_100 is present.
        if (!user.isNull("has_photo") && user.optInt("has_photo") != 1 && !user.optBoolean("has_photo")) return null
        return user.optString("photo_100").takeIf(::trustedUrl)
    }

    fun trustedUrl(raw: String): Boolean = raw.length in 1..4096 && runCatching {
        val uri = URI(raw)
        val host = uri.host?.lowercase().orEmpty()
        uri.scheme == "https" && uri.rawUserInfo == null && uri.port in setOf(-1, 443) &&
            uri.rawFragment == null && listOf("userapi.com", "vkuserphoto.ru").any { suffix ->
                host.endsWith(".$suffix") && host != ".$suffix"
            }
    }.getOrDefault(false)

    internal fun readBounded(input: InputStream): ByteArray {
        val output = ByteArrayOutputStream()
        val buffer = ByteArray(4096)
        while (true) {
            val n = input.read(buffer)
            if (n < 0) return output.toByteArray()
            require(output.size() + n <= MAX_IMAGE_BYTES)
            output.write(buffer, 0, n)
        }
    }

    suspend fun fetch(boundClient: OkHttpClient, url: String): String? {
        require(trustedUrl(url))
        // The supplied client already pins sockets and DNS to the physical Network.
        val client = boundClient.newBuilder().callTimeout(4, TimeUnit.SECONDS)
            .connectTimeout(3, TimeUnit.SECONDS).readTimeout(3, TimeUnit.SECONDS)
            .followRedirects(false).followSslRedirects(false).build()
        val bytes = suspendCancellableCoroutine<ByteArray> { continuation ->
            val call = client.newCall(Request.Builder().url(url).get()
                .header("Cache-Control", "no-store").header("Connection", "close").build())
            continuation.invokeOnCancellation { call.cancel() }
            call.enqueue(object : Callback {
                override fun onFailure(call: Call, e: IOException) {
                    if (continuation.isActive) continuation.resumeWithException(e)
                }
                override fun onResponse(call: Call, response: Response) {
                    try {
                        val payload = response.use {
                            require(it.isSuccessful)
                            val body = requireNotNull(it.body)
                            require(body.contentLength() <= MAX_IMAGE_BYTES)
                            body.byteStream().use(::readBounded)
                        }
                        if (continuation.isActive) continuation.resume(payload)
                    } catch (e: Exception) {
                        if (continuation.isActive) continuation.resumeWithException(e)
                    }
                }
            })
        }
        return withContext(Dispatchers.IO) {
            val bounds = BitmapFactory.Options().apply { inJustDecodeBounds = true }
            BitmapFactory.decodeByteArray(bytes, 0, bytes.size, bounds)
            if (bounds.outWidth !in 1..512 || bounds.outHeight !in 1..512) return@withContext null
            val decoded = BitmapFactory.decodeByteArray(bytes, 0, bytes.size) ?: return@withContext null
            val thumbnail = Bitmap.createScaledBitmap(decoded, 96, 96, true)
            try {
                val output = ByteArrayOutputStream()
                if (!thumbnail.compress(Bitmap.CompressFormat.JPEG, 80, output) || output.size() > MAX_THUMBNAIL_BYTES) null
                else Base64.encodeToString(output.toByteArray(), Base64.NO_WRAP)
            } finally {
                if (thumbnail !== decoded) thumbnail.recycle()
                decoded.recycle()
            }
        }
    }
}

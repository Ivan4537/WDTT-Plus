package com.wdtt.plus.vk

import java.io.ByteArrayInputStream
import org.json.JSONArray
import org.json.JSONObject
import org.junit.Assert.*
import org.junit.Test

class VkAuthorizedAvatarTest {
    @Test fun avatarRequiresAnActualPhotoAndAnOfficialHttpsCdn() {
        fun profile(hasPhoto: Int, url: String) = JSONObject().put("response", JSONArray().put(
            JSONObject().put("has_photo", hasPhoto).put("photo_100", url)))
        val valid = "https://sun1-1.userapi.com/s/avatar.jpg?size=100"
        assertEquals(valid, VkAuthorizedAvatar.photoUrl(profile(1, valid)))
        assertNull(VkAuthorizedAvatar.photoUrl(profile(0, valid)))
        assertNull(VkAuthorizedAvatar.photoUrl(JSONObject()))
        for (invalid in listOf("http://sun1-1.userapi.com/a", "https://userapi.com.evil.example/a",
            "https://sun1-1.userapi.com@evil.example/a", "https://evil.example@sun1-1.userapi.com/a",
            "https://sun1-1.userapi.com:8443/a", "https://127.0.0.1/a", "file:///tmp/avatar",
            "https://sun1-1.userapi.com/a#fragment", "https://sun1-26.vkuserphoto.ru.evil.example/a",
            "https://evil.example@sun1-26.vkuserphoto.ru/a", "https://vkuserphoto.ru.evil.example/a",
            "http://sun1-26.vkuserphoto.ru/a", "https://sun1-26.vkuserphoto.ru:8443/a")) {
            assertNull(invalid, VkAuthorizedAvatar.photoUrl(profile(1, invalid)))
        }
    }

    @Test fun currentOfficialPhotoCdnWorksWithAndWithoutTheOptionalFlag() {
        val url = "https://sun1-26.vkuserphoto.ru/s/avatar.jpg?size=100"
        fun result(flag: Any? = null) = JSONObject().put("response", JSONArray().put(
            JSONObject().put("photo_100", url).apply { if (flag != null) put("has_photo", flag) }))
        assertEquals(url, VkAuthorizedAvatar.photoUrl(result(1)))
        assertEquals(url, VkAuthorizedAvatar.photoUrl(result(true)))
        assertEquals(url, VkAuthorizedAvatar.photoUrl(result()))
        assertNull(VkAuthorizedAvatar.photoUrl(result(0)))
        assertNull(VkAuthorizedAvatar.photoUrl(result(false)))
        assertNull(VkAuthorizedAvatar.photoUrl(result().apply {
            getJSONArray("response").getJSONObject(0).put("photo_100", "https://vk.ru/images/camera_100.png")
        }))
    }

    @Test fun oversizedImagesAreRejectedBeforeBitmapDecoding() {
        val allowed = ByteArray(VkAuthorizedAvatar.MAX_IMAGE_BYTES) { 7 }
        assertArrayEquals(allowed, VkAuthorizedAvatar.readBounded(ByteArrayInputStream(allowed)))
        try {
            VkAuthorizedAvatar.readBounded(ByteArrayInputStream(ByteArray(allowed.size + 1)))
            fail("Oversized image accepted")
        } catch (_: IllegalArgumentException) { }
    }
}

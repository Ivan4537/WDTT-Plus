using System.Buffers.Binary;
using System.Text.Json;

namespace Tarvis.Core;

public static class VkAvatarImage
{
    public static bool TrustedUrl(string value) => value.Length is > 0 and <= 4096 &&
        Uri.TryCreate(value, UriKind.Absolute, out var u) && u.Scheme == "https" && u.Port == 443 &&
        u.UserInfo.Length == 0 && u.Fragment.Length == 0 &&
        (u.Host.EndsWith(".userapi.com", StringComparison.Ordinal) || u.Host.EndsWith(".vkuserphoto.ru", StringComparison.Ordinal));

    public static string PhotoUrl(JsonElement user)
    {
        if (user.TryGetProperty("has_photo", out var flag) && flag.ValueKind != JsonValueKind.Null &&
            !(flag.ValueKind == JsonValueKind.True || flag.ValueKind == JsonValueKind.Number && flag.TryGetInt32(out int n) && n == 1)) return "";
        return user.TryGetProperty("photo_100", out var photo) && photo.ValueKind == JsonValueKind.String &&
            photo.GetString() is { } url && TrustedUrl(url) ? url : "";
    }

    public static bool Valid(ReadOnlySpan<byte> data)
    {
        if (data.Length is < 24 or > 24000) return false;
        static bool Size(int width, int height) => width is > 0 and <= 512 && height is > 0 and <= 512;
        if (data.StartsWith(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 }) && data.Slice(12, 4).SequenceEqual("IHDR"u8))
            return Size(BinaryPrimitives.ReadInt32BigEndian(data[16..]), BinaryPrimitives.ReadInt32BigEndian(data[20..]));
        if (!data.StartsWith(new byte[] { 255, 216 })) return false;
        for (int position = 2, segments = 0; position + 4 <= data.Length && segments < 128; segments++)
        {
            if (data[position++] != 255) return false;
            while (position < data.Length && data[position] == 255) position++;
            if (position + 3 > data.Length) return false;
            int marker = data[position++]; if (marker is 0 or 217 or 218) return false;
            int size = BinaryPrimitives.ReadUInt16BigEndian(data[position..]);
            if (size < 2 || position + size > data.Length) return false;
            if (marker is 192 or 193 or 194)
                return size >= 8 && Size(BinaryPrimitives.ReadUInt16BigEndian(data[(position + 5)..]), BinaryPrimitives.ReadUInt16BigEndian(data[(position + 3)..]));
            position += size;
        }
        return false;
    }
}

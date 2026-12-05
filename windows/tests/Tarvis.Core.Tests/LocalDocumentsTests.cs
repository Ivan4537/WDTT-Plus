using System.Text;
using Tarvis.Core;

namespace Tarvis.Core.Tests;

public sealed class LocalDocumentsTests
{
    [Theory] [InlineData(false)] [InlineData(true)]
    public async Task RefusedReplacementPreservesThePreviousFile(bool binary)
    {
        string directory = Path.Combine(Path.GetTempPath(), "wdtt-documents-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        string path = Path.Combine(directory, "document");
        byte[] previous = [0, 255, 128, 42];
        byte[] replacement = binary ? [137, 80, 78, 71] : Encoding.UTF8.GetBytes("Тестовый документ");
        Task Write(bool overwrite) => binary ? LocalDocuments.WriteBytesAsync(path, replacement, overwrite) : LocalDocuments.WriteAsync(path, "Тестовый документ", overwrite);
        try
        {
            await File.WriteAllBytesAsync(path, previous);
            await Assert.ThrowsAsync<IOException>(() => Write(false));
            Assert.Equal(previous, await File.ReadAllBytesAsync(path));
            Assert.Single(Directory.GetFiles(directory));
            await Write(true);
            Assert.Equal(replacement, await File.ReadAllBytesAsync(path));
            Assert.Single(Directory.GetFiles(directory));
        }
        finally { Directory.Delete(directory, recursive: true); }
    }
}

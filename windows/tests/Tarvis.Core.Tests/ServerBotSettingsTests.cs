using System.Text;
using Tarvis.Core;
using Tarvis.Protocol;

namespace Tarvis.Core.Tests;

public sealed class ServerBotSettingsTests
{
    [Fact]
    public void DisableRequiresExplicitSeparateIntent()
    {
        var keep = new ServerBotSettings(); keep.Validate();
        Assert.False(keep.Disable); Assert.False(keep.HasValues);
        var disable = new ServerBotSettings(disable: true); disable.Validate();
        Assert.True(disable.Disable); Assert.False(disable.HasValues);
        Assert.Throws<ProfileEditException>(() => new ServerBotSettings("123", "456:synthetic_token", disable: true).Validate());
    }
    [Fact]
    public void IncompleteCachedBotDoesNotBlockSshOrExplicitDisable()
    {
        var access = AdminTests.Access(); access.BotToken = "123:synthetic_old_token";
        access.Validate();
        new ServerBotSettings(disable: true).Validate();
        Assert.Throws<ProfileEditException>(() => new ServerBotSettings(access.BotAdminId, access.BotToken).Validate());
    }
    private sealed class Protection : IProfileProtection
    {
        public byte[] Protect(byte[] bytes) => bytes.Select(value => (byte)(value ^ 0x9a)).ToArray();
        public byte[] Unprotect(byte[] bytes) => Protect(bytes);
    }
    [Fact]
    public void BotCredentialsAreProfileScopedProtectedAndExcludedFromConnectionExports()
    {
        string directory = Directory.CreateTempSubdirectory("tarvis-bot-vault-").FullName;
        try
        {
            const string token = "123456:synthetic_private_bot_token";
            var vault = new ProfileRepository(directory, new Protection()); var store = vault.Load();
            var access = AdminTests.Access(); access.BotAdminId = "987654"; access.BotToken = token;
            store.Profiles[0].Connection = new() { Host = "server.example", Password = AdminTests.ClientPassword };
            store.Profiles[0].Server = access; vault.Save(store);
            var saved = vault.Load();
            Assert.Equal("987654", saved.Profiles[0].Server!.BotAdminId);
            Assert.Equal(token, saved.Profiles[0].Server!.BotToken);
            Assert.Null(saved.Profiles[1].Server);
            Assert.DoesNotContain(token, Encoding.UTF8.GetString(File.ReadAllBytes(Path.Combine(directory, "profiles.dpapi"))));
            Assert.DoesNotContain(token, access.ToString());
            Assert.DoesNotContain(token, saved.Profiles[0].ToString());
            Assert.DoesNotContain(token, ConnectionLink.Build(saved.Profiles[0].Connection));
            Assert.Null(ProfileEdits.Copy(saved, 0, 1).Profiles[1].Server);
            Assert.Null(ProfileEdits.Clear(saved, 0).Profiles[0].Server);
        }
        finally { Directory.Delete(directory, true); }
    }
}

using Tarvis.Core;

namespace Tarvis.Core.Tests;

public sealed class InterfaceNavigationTests
{
    [Fact]
    public void NewAccountStartsAsUserButExistingServerKeepsOwnerTools()
    {
        Assert.False(InterfaceNavigation.InitialOwnerMode(null, false));
        Assert.True(InterfaceNavigation.InitialOwnerMode(null, true));
        Assert.True(InterfaceNavigation.InitialOwnerMode(99, true));
    }

    [Fact]
    public void ExplicitUserChoiceWinsEvenWhenServerIsSaved()
    {
        Assert.False(InterfaceNavigation.InitialOwnerMode(0, true));
        Assert.True(InterfaceNavigation.InitialOwnerMode(1, false));
    }

    [Theory]
    [InlineData("Мой сервер")]
    [InlineData("Клиенты сервера")]
    [InlineData("Профиль владельца")]
    [InlineData("SSH-доступ")]
    [InlineData("Резервные копии")]
    [InlineData("Обслуживание")]
    [InlineData("Установка сервера")]
    [InlineData("Диагностика сервера")]
    public void HidingOwnerToolsLeavesCurrentServerPageSafely(string section)
    {
        Assert.Equal("Подключение", InterfaceNavigation.VisibleSection(section, false, false, true));
        Assert.Equal("Подключение", InterfaceNavigation.VisibleSection(section, true, true, true));
        Assert.Equal(section, InterfaceNavigation.VisibleSection(section, true, false, true));
    }

    [Theory]
    [InlineData("Подключение")]
    [InlineData("Параметры профиля")]
    [InlineData("Импорт и экспорт")]
    [InlineData("Правила VPN")]
    [InlineData("Доверенные сети")]
    [InlineData("Состояние подключения")]
    [InlineData("Приложение и устройство")]
    [InlineData("Журнал")]
    [InlineData("Настройки")]
    public void ClientPagesRemainAvailableInEitherMode(string section)
    {
        foreach (bool owner in new[] { false, true })
        foreach (bool managed in new[] { false, true })
            Assert.Equal(section, InterfaceNavigation.VisibleSection(section, owner, managed, true));
    }

    [Fact]
    public void ReadyProfileTemporarilyHidesOwnerToolsWithoutChangingPreference()
    {
        const bool savedOwner = true;
        Assert.False(InterfaceNavigation.CanManageServer(savedOwner, true));
        Assert.True(InterfaceNavigation.CanManageServer(savedOwner, false));
        Assert.Equal("Доступ и хеши", InterfaceNavigation.VisibleSection("Доступ и хеши", savedOwner, true, false));
        Assert.Equal("Подключение", InterfaceNavigation.VisibleSection("Доступ и хеши", savedOwner, false, true));
    }

    [Fact]
    public void ServerDiagnosticsNeedsSavedSshAccess()
    {
        Assert.Equal("Приложение и устройство", InterfaceNavigation.VisibleSection("Диагностика сервера", true, false, false));
    }
}

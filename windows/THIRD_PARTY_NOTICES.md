# Сторонние компоненты Windows

TARVIS сохраняет GPLv3; см. [LICENSE](../LICENSE) и указание авторства исходного
WDTT в [README](../README.md). Windows использует те же нативные исходники
и сохраняет сведения об авторах WARP/MASQUE и уведомление MIT
в [go_client/THIRD_PARTY_NOTICES.md](../go_client/THIRD_PARTY_NOTICES.md).
Этот текст поставляется рядом с транспортом как `WARP-MASQUE-NOTICES.txt`.

Версии зависимостей закреплены в `go_client/go.mod`, `go_client/go.sum`,
`windows/global.json` и `packages.lock.json` каждого проекта. Выпуск должен
включать исходные тексты применимых лицензий/уведомлений для фактически поставляемых
компонентов и обеспечивать доступ к соответствующим GPL-исходникам.
Тексты лицензий и уведомления поставщиков сохраняются на языке оригинала.

| Компонент | Источник и условия | Использование |
| --- | --- | --- |
| Go и стандартная библиотека | [Лицензия Go](https://go.dev/LICENSE), семейство BSD | Общий нативный транспорт |
| WireGuard для Windows v1.1.1 | `COPYING` закреплённого Go-модуля, MIT; копируется в `WireGuard-Windows-LICENSE.txt` пакета | API интерфейсов, маршрутов, DNS и динамические фильтры WFP |
| Wintun 0.14.1 | Официальный подписанный бинарный пакет и его отдельный `LICENSE.txt`; хеши в `go_client/wintun-artifacts.json` | Полный VPN IPv4, только опубликованный API `wintun.h` |
| wireguard-go | [COPYING исходного проекта](https://git.zx2c4.com/wireguard-go/tree/COPYING), MIT | Пользовательский WireGuard/netstack существующего модуля |
| gVisor netstack | [LICENSE исходного проекта](https://github.com/google/gvisor/blob/master/LICENSE), Apache-2.0 | Существующий сетевой стек прокси |
| Pion TURN/DTLS и вспомогательные модули | [Pion](https://github.com/pion), лицензии MIT закреплённых модулей | Существующий общий транспорт |
| tls-client/fhttp/uTLS/QUIC и остальные Go-модули | Точные лицензии/уведомления в каталогах закреплённых версий модулей | Общий транспорт; сохраняются уведомления всех транзитивных зависимостей |
| Среда .NET 10, DPAPI и ServiceController | [Лицензия среды](https://github.com/dotnet/runtime/blob/main/LICENSE.TXT), MIT и сторонние уведомления | Core, сервис, CLI и интерфейс |
| Windows App SDK 2.5.1 / WinUI | [Лицензия исходников](https://github.com/microsoft/WindowsAppSDK/blob/main/LICENSE) — MIT; бинарный NuGet содержит отдельные условия распространения Microsoft Windows App SDK в `license.txt` | Только настольный интерфейс; весь бинарный SDK нельзя обозначать просто как MIT |
| Microsoft.Web.WebView2 1.0.3719.77 | `LICENSE.txt` пакета, условия Microsoft для SDK из семейства BSD; у браузерной среды отдельные условия | Окна CAPTCHA и встроенного входа |
| Microsoft Edge WebView2 Evergreen Runtime x64 | Официальный автономный установщик Microsoft; [порядок распространения и установки](https://learn.microsoft.com/en-us/microsoft-edge/webview2/concepts/distribution), условия Microsoft внутри пакета; URL, размер и SHA-256 в `installer/webview2-artifact.json` | Обычный EXE загружает пакет при отсутствии подходящей среды; офлайн-режим включает его внутрь EXE. В отдельный MSI не входит |
| ZXing.Net 0.16.11 | [Метаданные проекта](https://github.com/micjahn/ZXing.Net/blob/master/zxing.nuspec), Apache-2.0; Copyright ZXing/ZXing.Net authors; полный текст в `ZXing-LICENSE.txt` | Формирование и чтение QR без копирования реализации Android |
| github.com/tailscale/wf | Коммит `6fbb0a674ee6`, BSD-3-Clause; Copyright 2021 The Inet.af AUTHORS; полный текст в `Tailscale-WFP-LICENSE.txt` | Динамические фильтры WFP для защищённых адресов раздельного VPN |
| go4.org/netipx | Коммит `7e7bdc8411bf`, BSD-3-Clause; оригинальный `LICENSE` закреплённого модуля копируется в `Netipx-LICENSE.txt` | Нормализация и вычитание IPv4-диапазонов |
| SSH.NET 2026.0.0 | [Лицензия MIT](https://github.com/sshnet/SSH.NET/blob/2026.0.0/LICENSE); Copyright Renci 2010–2026; пакет ссылается на коммит `7b2fd3dbf2c86a80a7b06cea020aa5f821c9902e` | Пользовательское администрирование через SSH; не входит в сервис LocalSystem |
| BouncyCastle.Cryptography 2.7.0 | [Лицензия MIT](https://github.com/bcgit/bc-csharp/blob/release/v2.7/LICENSE.md); Copyright Legion of the Bouncy Castle Inc. 2000–2026; коммит пакета `4007498b13582d90ee1eda5d9920c324428b98b3` | Транзитивная криптографическая зависимость SSH.NET |
| Microsoft.Extensions.Logging.Abstractions 8.0.3 / DependencyInjection.Abstractions 8.0.2 | Лицензия MIT проекта .NET; версии и хеши NuGet в `packages.lock.json` | Транзитивные зависимости SSH.NET |
| xUnit 2.9.3 / VS runner 4.0.0 / Test SDK 18.10.1 | Метаданные лицензий пакетов и уведомления исходных проектов | Зависимости тестов/сборки, не среды выполнения приложения |
| WiX | [Лицензия и политика обслуживания](https://docs.firegiant.com/wix/whatsnew/) | Сборка MSI и EXE; инструмент не устанавливается вместе с приложением |
| WiX Deployment Tools Foundation 5.0.2 | [Microsoft Reciprocal License](https://licenses.nuget.org/MS-RL), Copyright (c) .NET Foundation and contributors; полный текст в `WiX-DTF-LICENSE.txt`, [исходный код](https://github.com/wixtoolset/wix/tree/v5.0.2/src/dtf) | Проверка каталога и занятых файлов внутри MSI |

DLL Wintun включается скриптом сборки только после проверки хешей и подписи
WireGuard LLC. Оригинальная лицензия копируется рядом как `Wintun-LICENSE.txt`.
Условия готового бинарного пакета отличаются от GPLv2 исходников драйвера;
их нельзя заменять общей отметкой MIT/GPL всего приложения. WireGuardNT
и отдельный встраиваемый туннельный сервис не поставляются.
[Официальная страница Wintun](https://www.wintun.net/) содержит пакет и условия.

Флаги стран: [flag-icons 7.3.2](https://github.com/lipis/flag-icons/tree/v7.3.2),
Copyright (c) 2013 Panayiotis Lipiridis, MIT. Локальные SVG и полная лицензия
поставляются с графическим приложением в `Assets/Flags/`.

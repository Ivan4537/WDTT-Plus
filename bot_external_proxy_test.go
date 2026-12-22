package main

import (
	"context"
	"encoding/json"
	"html"
	"io"
	"net/http"
	"net/url"
	"os"
	"os/exec"
	"path/filepath"
	"strings"
	"testing"
	"time"
	"unicode/utf16"
	"unicode/utf8"
)

func TestFormatBotTrafficBytes(t *testing.T) {
	for _, tc := range []struct {
		bytes int64
		want  string
	}{
		{0, "0.00 МБ"},
		{1_000_000, "1.00 МБ"},
		{999_000_000, "999.00 МБ"},
		{999_990_000, "999.99 МБ"},
		{1_000_000_000, "1.00 ГБ"},
		{1_250_000_000, "1.25 ГБ"},
		{999_990_000_000, "999.99 ГБ"},
		{1_000_000_000_000, "1.00 ТБ"},
		{1_250_000_000_000, "1.25 ТБ"},
		{9_223_372_036_854_775_807, "9223372.04 ТБ"},
	} {
		if got := formatBotTrafficBytes(tc.bytes); got != tc.want {
			t.Errorf("formatBotTrafficBytes(%d) = %q, want %q", tc.bytes, got, tc.want)
		}
	}
}

func TestBotTrafficReportScalesEveryPeriodAndDirection(t *testing.T) {
	want := "↓1.25 ГБ / ↑2.50 ТБ"
	total := trafficTotals{Down: 1_250_000_000, Up: 2_500_000_000_000}
	if got := formatTrafficTotals(total); got != want {
		t.Fatalf("totals = %q, want %q", got, want)
	}
	if got := trafficPeriodReport(total, total, total, total); strings.Count(got, want) != 4 {
		t.Fatalf("not every period uses adaptive units: %s", got)
	}
	if got := formatTrafficTotals(trafficTotals{Down: 1_000_000, Up: 1_000_000_000}); got != "↓1.00 МБ / ↑1.00 ГБ" {
		t.Fatalf("directions must scale independently: %s", got)
	}
}

func TestExternalProxyTransparentCheckDoesNotCaptureRootXrayTraffic(t *testing.T) {
	script := outboundBotPrelude()

	for _, expected := range []string{
		`umask 077`,
		`install -d -m 0700 /etc/wdtt /etc/wdtt/outbound`,
		`chmod 0600 /etc/wdtt/outbound.json`,
		`WDTT_PROXY_TEST_SOURCE="$test_source"`,
		`iptables -t nat -I OUTPUT -s "$test_source" -p tcp -j WDTT_PROXY_TEST`,
		`curl --interface "$test_source"`,
	} {
		if !strings.Contains(script, expected) {
			t.Fatalf("outbound script does not contain %q", expected)
		}
	}

	legacyInsertion := `iptables -t nat -I OUTPUT -p tcp -m owner --uid-owner 0 -j WDTT_PROXY_TEST`
	if strings.Contains(script, legacyInsertion) {
		t.Fatalf("outbound script still captures every root TCP connection")
	}
}

func TestOutboundBotScriptsHaveValidBashSyntax(t *testing.T) {
	scripts := map[string]string{
		"local proxy install": localProxyInstallScript("wdttuser", "safePassword123", 1080),
		"local proxy check":   localProxyCheckScript(),
		"external proxy":      externalProxyEnableScript("socks5", "proxy.example.com", 1080, "user", "password"),
		"direct exit":         outboundDisableScript(),
		"status":              outboundStatusScript(),
	}
	for name, script := range scripts {
		t.Run(name, func(t *testing.T) {
			assertBashSyntax(t, script)
		})
	}
}

func TestLocalProxyUsesPinnedVerifiedReleaseAndPersistentFirewall(t *testing.T) {
	script := localProxyInstallScript("wdttuser", "safePassword123", 1080)

	for _, expected := range []string{
		`THREEPROXY_VERSION='0.9.7'`,
		botThreeProxySourceSHA256,
		"sha256sum 3proxy.tar.gz",
		"local-proxy-firewall",
		"ExecStartPost=/usr/local/lib/wdtt/local-proxy-firewall up",
		`--proxy-user "$PROXY_LOGIN:$PROXY_PASSWORD"`,
	} {
		if !strings.Contains(script, expected) {
			t.Fatalf("local proxy script does not contain %q", expected)
		}
	}
	if strings.Contains(script, "master.tar.gz") {
		t.Fatal("local proxy script still downloads mutable master.tar.gz")
	}
	if strings.Contains(script, `echo "SOCKS5: socks5://$PROXY_LOGIN:$PROXY_PASSWORD@`) {
		t.Fatal("local proxy result exposes the generated password")
	}
}

func TestExternalProxyUsesPersistentRoutesAndSeparateCredentials(t *testing.T) {
	script := externalProxyEnableScript("socks5", "proxy.example.com", 1080, "user", "password")

	for _, expected := range []string{
		"redsocks-routes",
		"ExecStartPost=/usr/local/lib/wdtt/redsocks-routes up",
		"ExecStopPost=/usr/local/lib/wdtt/redsocks-routes down",
		"WDTT_ERROR=external_proxy_route_install_failed",
	} {
		if !strings.Contains(script, expected) {
			t.Fatalf("external proxy script does not contain %q", expected)
		}
	}
}

func TestExternalProxyInputRejectsAmbiguousCredentials(t *testing.T) {
	if _, _, _, _, _, err := parseExternalProxyInput("socks5 proxy.example.com 1080 user:name password"); err == nil {
		t.Fatal("login with colon must be rejected")
	}
	if _, _, _, _, _, err := parseExternalProxyInput(`socks5 proxy.example.com 1080 user pass\"word`); err == nil {
		t.Fatal("credentials requiring config escaping must be entered from the app")
	}
}

func TestBotPasswordListSortsByLabelThenPassword(t *testing.T) {
	items := sortedBotPasswordItems(map[string]*PasswordEntry{
		"z-pass": &PasswordEntry{Label: "Дом"},
		"a-pass": &PasswordEntry{Label: "Дом"},
		"b-pass": &PasswordEntry{Label: "Ноутбук"},
		"c-pass": &PasswordEntry{},
	})

	got := make([]string, 0, len(items))
	for _, item := range items {
		got = append(got, item.Password)
	}
	want := []string{"c-pass", "a-pass", "z-pass", "b-pass"}
	if strings.Join(got, ",") != strings.Join(want, ",") {
		t.Fatalf("unexpected password order: got %v, want %v", got, want)
	}
}

func TestBotPasswordPaginationRowShowsRemainingCounts(t *testing.T) {
	first := botPasswordPaginationRow(0, 20)
	if len(first) != 1 || first[0]["text"] != "Вперёд (12) ▶️" || first[0]["callback_data"] != "listpage_1" {
		t.Fatalf("unexpected first page row: %#v", first)
	}

	middle := botPasswordPaginationRow(1, 20)
	if len(middle) != 2 ||
		middle[0]["text"] != "◀️ Назад (8)" ||
		middle[0]["callback_data"] != "listpage_0" ||
		middle[1]["text"] != "Вперёд (4) ▶️" ||
		middle[1]["callback_data"] != "listpage_2" {
		t.Fatalf("unexpected middle page row: %#v", middle)
	}

	last := botPasswordPaginationRow(2, 20)
	if len(last) != 1 || last[0]["text"] != "◀️ Назад (16)" || last[0]["callback_data"] != "listpage_1" {
		t.Fatalf("unexpected last page row: %#v", last)
	}
}

func TestBotBackButtonsUseConsistentLabel(t *testing.T) {
	source, err := os.ReadFile("bot.go")
	if err != nil {
		t.Fatal(err)
	}
	text := string(source)
	for _, forbidden := range []string{
		"◀️ Главное меню",
		"◀️ Сервер",
		"◀️ Настройки",
		"◀️ К списку",
		"◀️ Профиль владельца",
		"◀️ Отмена",
		"◀️ Назад к",
	} {
		if strings.Contains(text, forbidden) {
			t.Fatalf("bot back button label %q must be renamed to ◀️ Назад or made a non-back shortcut", forbidden)
		}
	}
}

func TestBotTrafficBackTargetsMatchEntryPoint(t *testing.T) {
	source, err := os.ReadFile("bot.go")
	if err != nil {
		t.Fatal(err)
	}
	text := string(source)
	for _, expected := range []string{
		`inlineButton("📊 Трафик", "status_traffic")`,
		`promptMessageID = sendTrafficMenu(token, adminID, menuMessageID, "status")`,
		`inlineButton("📊 Трафик", "settings_traffic")`,
		`promptMessageID = sendTrafficMenu(token, adminID, menuMessageID, "settings_maintenance")`,
	} {
		if !strings.Contains(text, expected) {
			t.Fatalf("bot traffic navigation does not contain %q", expected)
		}
	}
}

func assertBashSyntax(t *testing.T, script string) {
	t.Helper()
	file, err := os.CreateTemp("", "wdtt-outbound-*.sh")
	if err != nil {
		t.Fatal(err)
	}
	name := file.Name()
	defer os.Remove(name)
	if _, err := file.WriteString(script); err != nil {
		file.Close()
		t.Fatal(err)
	}
	if err := file.Close(); err != nil {
		t.Fatal(err)
	}
	output, err := exec.Command("bash", "-n", name).CombinedOutput()
	if err != nil {
		t.Fatalf("bash -n failed: %v\n%s", err, output)
	}
}

type botConversationStep struct {
	callback   string
	text       string
	wantText   string
	wantButton string
	messageID  int
}

type botTestMessage struct {
	Text        string `json:"text"`
	ParseMode   string `json:"parse_mode"`
	ReplyMarkup struct {
		Rows [][]struct {
			Text string `json:"text"`
			Data string `json:"callback_data"`
		} `json:"inline_keyboard"`
	} `json:"reply_markup"`
}

func setupBotOnboardingTest(t *testing.T) {
	t.Helper()
	oldDB, oldFile, oldKeys, oldLimit := db, dbFile, serverWrapKeys, maxGeneratedPasswords
	oldPorts, oldHost := getServerDefaultPorts(), getServerPublicIPOverride()
	t.Cleanup(func() {
		db, dbFile, serverWrapKeys, maxGeneratedPasswords = oldDB, oldFile, oldKeys, oldLimit
		setServerDefaultPorts(oldPorts)
		setServerPublicIPOverride(oldHost)
	})
	db = testDatabase("owner-secret", 0)
	db.DefaultPorts, db.PublicIP = "57000,57001,9100", "vpn.example.com"
	db.AdminProfile = AdminProfileEntry{VkHashes: "owner_hash", Ports: "58000,58001,9200"}
	dbFile = filepath.Join(t.TempDir(), "passwords.json")
	serverWrapKeys = newWrapKeyStore()
	maxGeneratedPasswords = 10
	setServerDefaultPorts(db.DefaultPorts)
	setServerPublicIPOverride(db.PublicIP)
}

// Exercise the real polling loop and Telegram payloads with an in-memory API.
// No request, including command registration, may reach Telegram or a VK account.
func runBotConversation(t *testing.T, steps ...botConversationStep) []botTestMessage {
	t.Helper()
	ctx, cancel := context.WithTimeout(context.Background(), 5*time.Second)
	defer cancel()
	oldTransport := http.DefaultTransport
	defer func() { http.DefaultTransport = oldTransport }()
	commandsDone := make(chan struct{})
	var messages []botTestMessage
	index := 0
	http.DefaultTransport = updateRoundTripFunc(func(request *http.Request) (*http.Response, error) {
		if request.URL.Host != "api.telegram.org" {
			t.Fatalf("unexpected external request: %s", request.URL.Host)
		}
		body := `{"ok":true,"result":{"message_id":42}}`
		switch {
		case strings.HasSuffix(request.URL.Path, "/setMyCommands"):
			close(commandsDone)
		case strings.HasSuffix(request.URL.Path, "/getUpdates"):
			if index == len(steps) {
				cancel()
				body = `{"ok":true,"result":[]}`
				break
			}
			step := steps[index]
			if step.wantText != "" || step.wantButton != "" {
				if len(messages) == 0 {
					t.Fatal("expected a bot prompt before the next update")
				}
				last := messages[len(messages)-1]
				if step.wantText != "" && !strings.Contains(last.Text, step.wantText) {
					t.Fatalf("step %d: prompt does not contain %q: %s", index, step.wantText, last.Text)
				}
				if step.wantButton != "" {
					found := false
					for _, row := range last.ReplyMarkup.Rows {
						for _, button := range row {
							found = found || button.Text == step.wantButton
						}
					}
					if !found {
						t.Fatalf("step %d: button %q is missing", index, step.wantButton)
					}
				}
			}
			index++
			update := map[string]interface{}{"update_id": index}
			if step.callback != "" {
				messageID := step.messageID
				if messageID == 0 {
					messageID = 42
				}
				update["callback_query"] = map[string]interface{}{
					"id": "test-callback", "data": step.callback,
					"message": map[string]interface{}{"message_id": messageID, "chat": map[string]int{"id": 7}},
				}
			} else {
				update["message"] = map[string]interface{}{
					"message_id": 100 + index, "text": step.text, "chat": map[string]int{"id": 7},
				}
			}
			encoded, err := json.Marshal(map[string]interface{}{"ok": true, "result": []interface{}{update}})
			if err != nil {
				t.Fatal(err)
			}
			body = string(encoded)
		case strings.HasSuffix(request.URL.Path, "/sendMessage"), strings.HasSuffix(request.URL.Path, "/editMessageText"):
			var message botTestMessage
			if err := json.NewDecoder(request.Body).Decode(&message); err != nil {
				t.Fatal(err)
			}
			messages = append(messages, message)
		}
		return &http.Response{StatusCode: http.StatusOK, Header: make(http.Header), Body: io.NopCloser(strings.NewReader(body))}, nil
	})
	botLoopContext(ctx, "test-token", "7", nil)
	select {
	case <-commandsDone:
	case <-time.After(time.Second):
		t.Fatal("command registration did not finish")
	}
	if index != len(steps) {
		t.Fatalf("conversation stopped after %d of %d steps", index, len(steps))
	}
	return messages
}

func botTestLink(t *testing.T, text string) url.Values {
	t.Helper()
	start := strings.Index(text, "wdtt://connect?")
	if start < 0 {
		t.Fatalf("connection link missing from bot message: %s", text)
	}
	end := strings.Index(text[start:], "`")
	if end < 0 {
		t.Fatal("connection link is not enclosed in code markup")
	}
	parsed, err := url.Parse(text[start : start+end])
	if err != nil {
		t.Fatal(err)
	}
	values := parsed.Query()
	if values.Get("v") != "1" || !values.Has("hashes") {
		t.Fatal("connection link has an incomplete v1 contract")
	}
	return values
}

func TestBotCreatesHashlessClientAndShowsLink(t *testing.T) {
	for _, customPorts := range []bool{false, true} {
		t.Run(map[bool]string{false: "default ports and automatic password", true: "custom ports and manual password"}[customPorts], func(t *testing.T) {
			setupBotOnboardingTest(t)
			steps := []botConversationStep{
				{callback: "menu_new"}, {callback: "new_days_30"}, {callback: "label_custom"},
				{text: "Телефон"},
			}
			wantPort := "57000"
			if customPorts {
				steps = append(steps, botConversationStep{callback: "ports_custom", wantText: "57000, 57001, 9100"}, botConversationStep{text: "59000,59001,9300"})
				wantPort = "59000"
			} else {
				steps = append(steps, botConversationStep{callback: "ports_def", wantText: "57000, 57001, 9100"})
			}
			steps = append(steps,
				botConversationStep{text: ",", wantButton: "Пропустить", wantText: "Без аккаунта"},
				botConversationStep{callback: "hash_skip", wantButton: "Пропустить", wantText: "хеш не должен быть пустым"},
			)
			if customPorts {
				steps = append(steps, botConversationStep{callback: "new_password_manual", wantText: "Пароль клиента"}, botConversationStep{text: "ABCDEFGHJKLMNPQR"})
			} else {
				steps = append(steps, botConversationStep{callback: "new_password_auto", wantText: "Пароль клиента"})
			}
			messages := runBotConversation(t, steps...)
			if len(db.Passwords) != 1 || serverWrapKeys.Count() != 1 {
				t.Fatal("client was not created and activated live")
			}
			created := messages[len(messages)-1]
			if !strings.Contains(created.Text, botNoHashHint) {
				t.Fatal("missing accountless connection guidance")
			}
			link := botTestLink(t, created.Text)
			if link.Get("host") != "vpn.example.com" || link.Get("dtls") != wantPort || link.Get("hashes") != "" || link.Get("name") != "Телефон" {
				t.Fatal("hashless client link did not preserve connection settings")
			}
			password := link.Get("password")
			entry := db.Passwords[password]
			if entry == nil || entry.VkHash != "" || entry.ExpiresAt <= time.Now().Unix() || db.AdminProfile.VkHashes != "owner_hash" {
				t.Fatal("client creation lost expiry, hashes, or owner isolation")
			}
			stored, err := loadDatabaseFile(dbFile)
			if err != nil || stored.Passwords[password] == nil || stored.Passwords[password].VkHash != "" {
				t.Fatal("hashless client was not persisted")
			}
			messages = runBotConversation(t, botConversationStep{callback: "viewpass_" + password})
			if got := botTestLink(t, messages[len(messages)-1].Text); got.Encode() != link.Encode() {
				t.Fatal("client card lost the hashless connection link")
			}
		})
	}
}

func TestBotHashSkipDoesNotLeakPreviousClientHashes(t *testing.T) {
	setupBotOnboardingTest(t)
	messages := runBotConversation(t,
		botConversationStep{callback: "menu_new"}, botConversationStep{callback: "new_days_0"},
		botConversationStep{callback: "label_skip"}, botConversationStep{callback: "ports_def"},
		botConversationStep{text: "https://vk.com/call/join/first_hash?from=test", wantButton: "Пропустить"},
		botConversationStep{callback: "new_password_auto"},
		botConversationStep{callback: "menu_new"}, botConversationStep{callback: "new_days_0"},
		botConversationStep{callback: "label_skip"}, botConversationStep{callback: "ports_def"},
		botConversationStep{callback: "hash_skip"}, botConversationStep{callback: "new_password_auto"},
	)
	if len(db.Passwords) != 2 || serverWrapKeys.Count() != 2 {
		t.Fatal("client creation flow did not finish twice")
	}
	withHash, withoutHash := 0, 0
	for _, entry := range db.Passwords {
		switch entry.VkHash {
		case "first_hash":
			withHash++
		case "":
			withoutHash++
		default:
			t.Fatal("unexpected hash after creating two clients")
		}
	}
	if withHash != 1 || withoutHash != 1 || botTestLink(t, messages[len(messages)-1].Text).Get("hashes") != "" {
		t.Fatal("previous client hashes leaked into the next client")
	}
}

func TestBotOwnerLinkWithoutHashesAndStaleSkip(t *testing.T) {
	for _, action := range []string{"owner_link", "mainlink"} {
		t.Run(action, func(t *testing.T) {
			setupBotOnboardingTest(t)
			db.AdminProfile.VkHashes = ""
			db.AdminProfile.ProfileName = "Дом & работа"
			messages := runBotConversation(t, botConversationStep{callback: action}, botConversationStep{callback: "hash_skip"})
			if len(messages) != 1 || !strings.Contains(messages[0].Text, botNoHashHint) {
				t.Fatal("owner link is blocked by hashes or stale skip changed the menu")
			}
			link := botTestLink(t, messages[0].Text)
			if link.Get("password") != db.MainPassword || link.Get("hashes") != "" || link.Get("dtls") != "58000" || link.Get("name") != "Дом & работа" || len(db.Passwords) != 0 {
				t.Fatal("owner link altered profile settings or created a client")
			}
		})
	}
}

func TestBotHashSkipRequiresCurrentPrompt(t *testing.T) {
	setupBotOnboardingTest(t)
	messages := runBotConversation(t,
		botConversationStep{callback: "menu_new"}, botConversationStep{callback: "new_days_0"},
		botConversationStep{callback: "label_skip"}, botConversationStep{callback: "ports_def"},
		botConversationStep{callback: "hash_skip", messageID: 41},
		botConversationStep{callback: "hash_skip", wantButton: "Пропустить"},
		botConversationStep{callback: "mainmenu", wantText: "Пароль клиента"},
		botConversationStep{callback: "hash_skip"},
	)
	if !strings.Contains(messages[len(messages)-1].Text, "TARVIS Менеджер") || len(db.Passwords) != 0 {
		t.Fatal("stale skip bypassed cancellation or changed the creation state")
	}
}

func TestBotImportsHashlessClient(t *testing.T) {
	setupBotOnboardingTest(t)
	transfer, err := encodeClientTransfer("ABCDEFGHJKLMNPQR", &PasswordEntry{Label: "Ноутбук"})
	if err != nil {
		t.Fatal(err)
	}
	messages := runBotConversation(t,
		botConversationStep{callback: "import_client"}, botConversationStep{text: transfer},
		botConversationStep{callback: "confirm_import_client", wantText: "не заданы"},
	)
	last := messages[len(messages)-1].Text
	link := botTestLink(t, last)
	if !strings.Contains(last, botNoHashHint) || link.Get("password") != "ABCDEFGHJKLMNPQR" || link.Get("hashes") != "" || link.Get("name") != "Ноутбук" || link.Get("dtls") != "57000" {
		t.Fatal("import did not produce the hashless client connection link")
	}
	if len(db.Passwords) != 1 || serverWrapKeys.Count() != 1 {
		t.Fatal("imported client was not activated live")
	}
}

func TestClientLabelNormalizationPreservesTextAndClientBounds(t *testing.T) {
	for _, tc := range []struct{ name, input, want string }{
		{"punctuation", "@Иван_1-#2 [x](z) *a* `b` \\_+={}|!", "@Иван_1-#2 [x](z) *a* `b` \\_+={}|!"},
		{"spaces and controls", " \tТелефон\x00_1\n\r  дом\x7f\u0085друг  ", "Телефон_1 дом друг"},
		{"invalid UTF-8", "имя\xff_1", "имя_1"},
		{"empty", "\x00\t\r\n\x7f", ""},
		{"literal dash", "-", "-"},
		{"limit", strings.Repeat("я", 41), strings.Repeat("я", 40)},
		{"emoji at limit", strings.Repeat("a", 38) + "🐉z", strings.Repeat("a", 38) + "🐉"},
		{"whole emoji", strings.Repeat("a", 39) + "🐉", strings.Repeat("a", 39)},
		{"emoji label", strings.Repeat("🐉", 21), strings.Repeat("🐉", 20)},
	} {
		t.Run(tc.name, func(t *testing.T) {
			got := normalizePasswordLabel(tc.input)
			if got != tc.want {
				t.Fatalf("label = %q, want %q", got, tc.want)
			}
			if !utf8.ValidString(got) || len(utf16.Encode([]rune(got))) > 40 {
				t.Fatal("label cannot be imported by Android/Windows")
			}
			if normalizePasswordLabel(got) != got {
				t.Fatal("normalization is not stable across export/import")
			}
		})
	}
}

// Interpret the legacy Markdown subset used by these menus. Inside an entity
// Telegram does not process escapes; outside it only _, *, ` and [ are escaped.
// This checks the actual visible text, not just the presence of backslashes.
func botRenderedMarkdown(t *testing.T, message botTestMessage) string {
	t.Helper()
	if message.ParseMode != "Markdown" {
		t.Fatalf("unexpected parse mode %q", message.ParseMode)
	}
	var visible strings.Builder
	text := message.Text
	for i := 0; i < len(text); {
		if text[i] == '\\' && i+1 < len(text) && strings.ContainsRune("_*`[", rune(text[i+1])) {
			visible.WriteByte(text[i+1])
			i += 2
			continue
		}
		if text[i] == '[' {
			t.Fatal("unexpected link entity in a client menu")
		}
		if strings.ContainsRune("_*`", rune(text[i])) {
			end := strings.IndexByte(text[i+1:], text[i])
			if end < 0 {
				t.Fatal("unclosed Markdown entity in a client menu")
			}
			visible.WriteString(text[i+1 : i+1+end])
			i += end + 2
			continue
		}
		visible.WriteByte(text[i])
		i++
	}
	return visible.String()
}

func TestBotClientNamesSurviveMessagesButtonsLinksAndExport(t *testing.T) {
	setupBotOnboardingTest(t)
	const name = "@Иван_1-#2 [x](z) *a* `b` \\_ <>&"
	messages := runBotConversation(t,
		botConversationStep{callback: "menu_new"}, botConversationStep{callback: "new_days_0"},
		botConversationStep{callback: "label_custom"}, botConversationStep{text: name},
		botConversationStep{callback: "ports_def"}, botConversationStep{callback: "hash_skip"},
		botConversationStep{callback: "new_password_auto"},
	)
	created := messages[len(messages)-1]
	link := botTestLink(t, created.Text)
	password := link.Get("password")
	if db.Passwords[password].Label != name || link.Get("name") != name {
		t.Fatal("creation or link changed the client's name")
	}
	if !strings.Contains(botRenderedMarkdown(t, created), name) {
		t.Fatal("created message changed the name")
	}

	messages = runBotConversation(t,
		botConversationStep{callback: "viewpass_" + password},
		botConversationStep{callback: "backlist"},
		botConversationStep{callback: "editpass_" + password},
		botConversationStep{callback: "exportclient_" + password},
	)
	if len(messages) != 4 {
		t.Fatalf("expected four client views, got %d", len(messages))
	}
	for _, message := range messages[:3] {
		if !strings.Contains(botRenderedMarkdown(t, message), name) {
			t.Fatal("client view changed the visible name")
		}
	}
	foundButton := false
	for _, row := range messages[1].ReplyMarkup.Rows {
		for _, button := range row {
			if button.Data == "viewpass_"+password {
				foundButton = button.Text == "🔍 "+name
			}
		}
	}
	if !foundButton {
		t.Fatal("client button changed the name or callback identity")
	}
	exported := messages[3]
	if exported.ParseMode != "HTML" || strings.Count(exported.Text, "<pre>") != 1 || strings.Count(exported.Text, "</pre>") != 1 {
		t.Fatal("export must contain one complete copyable code block")
	}
	_, code, _ := strings.Cut(exported.Text, "<pre>")
	code, _, _ = strings.Cut(code, "</pre>")
	if strings.ContainsAny(code, "<>") {
		t.Fatal("export data contains unescaped HTML")
	}
	payload, err := decodeClientTransfer(html.UnescapeString(code))
	if err != nil || payload.Label != name || payload.Password != password {
		t.Fatalf("copying the Telegram export changes client data: %v", err)
	}
	stored, err := loadDatabaseFile(dbFile)
	if err != nil || stored.Passwords[password].Label != name {
		t.Fatal("persisted name changed")
	}
}

func TestBotImportedNamesAndExpiredClientPreviewKeepPunctuation(t *testing.T) {
	setupBotOnboardingTest(t)
	const name = "[телефон]_2 * + # `тест` \\"
	const password = "ABCDEFGHJKLMNPQR"
	transfer, err := encodeClientTransfer(password, &PasswordEntry{Label: name})
	if err != nil {
		t.Fatal(err)
	}
	messages := runBotConversation(t,
		botConversationStep{callback: "import_client"}, botConversationStep{text: transfer},
		botConversationStep{callback: "confirm_import_client"},
	)
	for _, message := range messages[1:] {
		if !strings.Contains(botRenderedMarkdown(t, message), name) {
			t.Fatal("import preview or result changed the name")
		}
	}
	if db.Passwords[password].Label != name {
		t.Fatal("import changed the stored name")
	}
	db.Passwords[password].ExpiresAt = time.Now().Add(-time.Hour).Unix()
	messages = runBotConversation(t, botConversationStep{callback: "settings_cleanup_expired"})
	if !strings.Contains(botRenderedMarkdown(t, messages[0]), name) {
		t.Fatal("cleanup preview changed the name")
	}
}

func TestBotDashNameAndExplicitClearAreDistinct(t *testing.T) {
	setupBotOnboardingTest(t)
	const password = "ABCDEFGHJKLMNPQR"
	if _, _, err := createBotClient(nil, password, 0, 0, "original", "", "57000,57001,9100", false); err != nil {
		t.Fatal(err)
	}
	runBotConversation(t, botConversationStep{callback: "edit_label_" + password}, botConversationStep{text: "-", wantButton: "Очистить"})
	if db.Passwords[password].Label != "-" {
		t.Fatal("a literal dash was treated as a clear command")
	}
	runBotConversation(t, botConversationStep{callback: "edit_label_" + password}, botConversationStep{callback: "clear_label_" + password}, botConversationStep{text: "unrelated message"})
	if db.Passwords[password].Label != "" {
		t.Fatal("explicit clear left an active rename prompt")
	}
}

func TestBotLiteralMarkdownPreservesDelimitersAndBackslashes(t *testing.T) {
	for _, value := range []string{"", "_", "*", "[x](z)", "`", "``", "```", "a`b", "`a`", "\\", "\\_", "a\\`b\\", "🐉_1-#"} {
		got := botRenderedMarkdown(t, botTestMessage{Text: mdText(value), ParseMode: "Markdown"})
		if got != value {
			t.Fatalf("Telegram changes literal %q to %q", value, got)
		}
	}
}

func TestBotExportParseModeSurvivesSendAndEditFallbacks(t *testing.T) {
	for _, tc := range []struct {
		name       string
		messageID  int
		editResult string
		networkErr bool
		wantID     int
		wantCalls  int
	}{
		{name: "new message", wantID: 84, wantCalls: 1},
		{name: "edit", messageID: 42, editResult: `{"ok":true}`, wantID: 42, wantCalls: 1},
		{name: "unchanged", messageID: 42, editResult: `{"ok":false,"description":"Bad Request: message is not modified"}`, wantID: 42, wantCalls: 1},
		{name: "edit rejected", messageID: 42, editResult: `{"ok":false,"description":"message cannot be edited"}`, wantID: 84, wantCalls: 2},
		{name: "invalid response", messageID: 42, editResult: `invalid`, wantID: 84, wantCalls: 2},
		{name: "network error", messageID: 42, networkErr: true, wantID: 84, wantCalls: 2},
	} {
		t.Run(tc.name, func(t *testing.T) {
			oldTransport := http.DefaultTransport
			defer func() { http.DefaultTransport = oldTransport }()
			calls := 0
			const text = "<pre>{&#34;label&#34;:&#34;`a`_1 &amp; &lt;b&gt;&#34;}</pre>"
			http.DefaultTransport = updateRoundTripFunc(func(request *http.Request) (*http.Response, error) {
				calls++
				if request.URL.Host != "api.telegram.org" {
					t.Fatal("unexpected external request")
				}
				var message botTestMessage
				if err := json.NewDecoder(request.Body).Decode(&message); err != nil {
					t.Fatal(err)
				}
				if message.ParseMode != "HTML" || message.Text != text {
					t.Fatal("send or edit fallback changed the export data or parse mode")
				}
				body := `{"ok":true,"result":{"message_id":84}}`
				if strings.HasSuffix(request.URL.Path, "/editMessageText") {
					if tc.networkErr {
						return nil, io.ErrUnexpectedEOF
					}
					body = tc.editResult
				} else if !strings.HasSuffix(request.URL.Path, "/sendMessage") {
					t.Fatal("unexpected Telegram method")
				}
				return &http.Response{StatusCode: http.StatusOK, Header: make(http.Header), Body: io.NopCloser(strings.NewReader(body))}, nil
			})
			if id := sendOrEditTelegramWithParseMode("test-token", 7, tc.messageID, text, nil, "HTML"); id != tc.wantID || calls != tc.wantCalls {
				t.Fatalf("message ID %d / %d calls, want %d / %d", id, calls, tc.wantID, tc.wantCalls)
			}
		})
	}
}

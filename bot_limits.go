package main

import (
	"fmt"
	"math/big"
	"path/filepath"
	"strconv"
	"strings"
	"time"
)

type botLimitEditor struct {
	target string
	draft  ClientLimits
	reset  bool
	custom string
	serial int
}

func limitNumber(value, divisor int64) string {
	return strconv.FormatFloat(float64(value)/float64(divisor), 'f', -1, 64)
}
func clientLimitsSummary(l ClientLimits) string {
	quota := "без ограничений"
	if l.QuotaBytes > 0 {
		quota = limitNumber(l.QuotaBytes, 1_000_000_000) + " ГБ"
	}
	speed := func(n int64) string {
		if n == 0 {
			return "без ограничений"
		}
		return limitNumber(n, 1000) + " Мбит/с"
	}
	if l.split() {
		quota = "раздельно · приём " + quotaVolume(l.DownloadQuotaBytes) + " · отдача " + quotaVolume(l.UploadQuotaBytes)
	}
	return "Трафик: " + quota + "\nСкачивание: " + speed(l.DownloadKbps) + "\nОтдача: " + speed(l.UploadKbps)
}

func parseClientLimitInput(value, field string) (int64, error) {
	value = strings.ReplaceAll(strings.TrimSpace(value), ",", ".")
	if value == "" || len(value) > 20 {
		return 0, fmt.Errorf("введите число, 0 — без ограничений")
	}
	for _, c := range value {
		if (c < '0' || c > '9') && c != '.' {
			return 0, fmt.Errorf("введите положительное число или 0")
		}
	}
	r, ok := new(big.Rat).SetString(value)
	if !ok {
		return 0, fmt.Errorf("неверный формат числа")
	}
	multiplier, maximum := int64(1000), maxClientRateKbps
	if strings.HasPrefix(field, "quota") {
		multiplier, maximum = 1_000_000_000, maxClientQuotaBytes
	}
	r.Mul(r, new(big.Rat).SetInt64(multiplier))
	if !r.IsInt() || !r.Num().IsInt64() || r.Num().Int64() < 0 || r.Num().Int64() > maximum {
		return 0, fmt.Errorf("значение вне допустимого диапазона")
	}
	return r.Num().Int64(), nil
}

func quotaVolume(n int64) string {
	if n == 0 {
		return "без ограничений"
	}
	return limitNumber(n, 1_000_000_000) + " ГБ"
}
func clientLimitEventText(code string) string {
	if strings.HasPrefix(code, "download_quota_") {
		return "Приём: " + clientLimitEventText(strings.TrimPrefix(code, "download_"))
	}
	if strings.HasPrefix(code, "upload_quota_") {
		return "Отдача: " + clientLimitEventText(strings.TrimPrefix(code, "upload_"))
	}
	switch code {
	case "limits_updated":
		return "Ограничения изменены"
	case "quota_reset":
		return "Начат новый отсчёт квоты"
	case "quota_exhausted":
		return "Квота исчерпана; передача остановлена"
	case "quota_near_limit":
		return "Израсходовано 90% квоты"
	case "quota_available":
		return "Квота снова доступна"
	case "quota_held":
		return "Передача приостановлена на время переноса"
	case "quota_resumed":
		return "Передача после переноса разрешена"
	case "quota_recovered":
		return "Расход восстановлен после остановки; резерв до 1 МиБ на направление учтён в квоте"
	case "quota_storage_failed":
		return "Ошибка сохранения расхода; передача приостановлена"
	case "quota_storage_recovered":
		return "Сохранение расхода восстановлено; передача разрешена"
	default:
		return "Событие управления ограничениями"
	}
}

func (e *botLimitEditor) show(token string, adminID int64, messageID int, note string) int {
	prefix := fmt.Sprintf("cl_%d_", e.serial)
	text := "⚙️ *Трафик и скорость*\n\n" + clientLimitsSummary(e.draft) + "\n\nКвота общая или по направлениям; смена режима сохраняет расход. При исчерпании одного направления TCP может перестать работать в обоих. Автоматического сброса нет. 0 — без ограничений. Скорость суммарная для всех потоков; общий лимит сервера сохраняется.\n"
	if e.target != "new" {
		text += "Расход квоты: " + limitNumber(e.draft.UsedBytes, 1_000_000_000) + " ГБ\n"
	}
	if e.draft.QuotaHeld {
		text += "⚠️ Передача приостановлена до завершения переноса.\n"
	}
	if e.reset {
		text += "При сохранении расход квоты будет сброшен.\n"
	}
	if e.draft.split() {
		text += "Приём: " + limitNumber(e.draft.DownloadUsedBytes, 1_000_000_000) + " ГБ" + " · отдача: " + limitNumber(e.draft.UploadUsedBytes, 1_000_000_000) + " ГБ" + "\n"
		if e.draft.unattributed() > 0 {
			text += "⚠️ Старый расход без направления: " + quotaVolume(e.draft.unattributed()) + "; учитывается в обеих квотах.\n"
		}
	}
	text += note
	rows := [][]map[string]interface{}{
		{inlineButton("↔️ Общая / раздельно", prefix+"mode")},
		{inlineButton("📊 Общая квота", prefix+"field_quota")},
		{inlineButton("⬇️ Скачивание", prefix+"field_down"), inlineButton("⬆️ Отдача", prefix+"field_up")},
	}
	if e.draft.split() {
		rows = append(rows[:1], rows[2:]...)
		rows = append(rows, []map[string]interface{}{inlineButton("📥 Квота приёма", prefix+"field_quotad"), inlineButton("📤 Квота отдачи", prefix+"field_quotau")})
	}
	if e.target != "new" {
		rows = append(rows, []map[string]interface{}{inlineButton("🔄 Начать отсчёт заново", prefix+"reset")}, []map[string]interface{}{inlineButton("📋 Журнал", prefix+"journal")})
	}
	rows = append(rows, []map[string]interface{}{inlineButton("✅ Сохранить", prefix+"save"), inlineButton("◀️ Назад", prefix+"back")})
	return sendOrEditTelegram(token, adminID, messageID, text, inlineKeyboard(rows...))
}

func (e *botLimitEditor) callback(data, token string, adminID int64, messageID int, newLimits *ClientLimits) (int, bool) {
	if strings.HasPrefix(data, "limits_") {
		target := strings.TrimPrefix(data, "limits_")
		l := *newLimits
		if target != "new" {
			dbMutex.Lock()
			entry := db.Passwords[target]
			if entry == nil {
				dbMutex.Unlock()
				return messageID, true
			}
			l = entry.Limits
			dbMutex.Unlock()
		}
		e.serial++
		e.target, e.draft, e.reset, e.custom = target, l, false, ""
		return e.show(token, adminID, messageID, ""), true
	}
	if !strings.HasPrefix(data, "cl_") {
		return messageID, false
	}
	prefix := fmt.Sprintf("cl_%d_", e.serial)
	if e.target == "" || !strings.HasPrefix(data, prefix) {
		return messageID, true
	}
	action := strings.TrimPrefix(data, prefix)
	e.custom = ""
	switch {
	case action == "back":
		if e.target == "new" {
			return showNewClientPasswordMode(token, adminID, messageID, *newLimits), true
		}
		return showPasswordEditMenu(token, adminID, messageID, e.target), true
	case action == "save":
		if e.target == "new" {
			*newLimits = e.draft
			return showNewClientPasswordMode(token, adminID, messageID, *newLimits), true
		}
		args := []string{"--password", e.target, "--quota-bytes", strconv.FormatInt(e.draft.QuotaBytes, 10), "--download-kbps", strconv.FormatInt(e.draft.DownloadKbps, 10), "--upload-kbps", strconv.FormatInt(e.draft.UploadKbps, 10), "--expected-revision", strconv.FormatInt(e.draft.Revision, 10)}
		args = append(args, "--quota-mode", e.draft.QuotaMode, "--download-quota-bytes", strconv.FormatInt(e.draft.DownloadQuotaBytes, 10), "--upload-quota-bytes", strconv.FormatInt(e.draft.UploadQuotaBytes, 10))
		if e.reset {
			args = append(args, "--reset-quota")
		}
		dbMutex.Lock()
		response, err := adminSetClientLimits(filepath.Dir(dbFile), db, args)
		dbMutex.Unlock()
		if err != nil {
			return e.show(token, adminID, messageID, "\n❌ "+mdCode(err.Error())), true
		}
		e.draft, e.reset = response.Password.Limits, false
		return e.show(token, adminID, messageID, "\n✅ Сохранено"), true
	case action == "mode":
		if e.draft.split() {
			e.draft.QuotaMode = "total"
		} else {
			e.draft.QuotaMode = "split"
		}
	case action == "reset":
		e.reset = !e.reset
	case strings.HasPrefix(action, "journal"):
		text := "📋 *Журнал ограничений*\n"
		page, _ := strconv.Atoi(strings.TrimPrefix(action, "journal_"))
		page = max(0, min(page, max(0, (len(e.draft.Events)-1)/10)))
		for i := len(e.draft.Events) - 1 - page*10; i >= max(0, len(e.draft.Events)-(page+1)*10); i-- {
			event := e.draft.Events[i]
			icon := "ℹ️"
			if event.Level == "error" {
				icon = "❌"
			} else if event.Level == "warning" {
				icon = "⚠️"
			}
			text += "\n" + icon + " " + time.Unix(event.At, 0).Format("02.01 15:04") + " · " + clientLimitEventText(event.Code)
		}
		if len(e.draft.Events) == 0 {
			text += "\nСобытий пока нет."
		}
		rows := [][]map[string]interface{}{}
		if page > 0 {
			rows = append(rows, []map[string]interface{}{inlineButton("◀️", prefix+"journal_"+strconv.Itoa(page-1))})
		}
		if (page+1)*10 < len(e.draft.Events) {
			rows = append(rows, []map[string]interface{}{inlineButton("▶️", prefix+"journal_"+strconv.Itoa(page+1))})
		}
		rows = append(rows, []map[string]interface{}{inlineButton("◀️ Назад", prefix+"overview")})
		return sendOrEditTelegram(token, adminID, messageID, text, inlineKeyboard(rows...)), true
	case strings.HasPrefix(action, "field_"):
		field := strings.TrimPrefix(action, "field_")
		if field != "quota" && field != "quotad" && field != "quotau" && field != "down" && field != "up" {
			return messageID, true
		}
		values := []string{"0", "0.8", "1", "5", "10", "50", "100"}
		unit := "Мбит/с (0,8 Мбит/с ≈ 100 КБ/с)"
		if strings.HasPrefix(field, "quota") {
			values = []string{"0", "5", "10", "50", "100", "500"}
			unit = "ГБ"
		}
		rows := [][]map[string]interface{}{}
		for _, value := range values {
			label := value
			if value == "0" {
				label = "∞ Без ограничений"
			}
			rows = append(rows, []map[string]interface{}{inlineButton(label, prefix+"set_"+field+"_"+value)})
		}
		rows = append(rows, []map[string]interface{}{inlineButton("✏️ Своё значение", prefix+"custom_"+field)}, []map[string]interface{}{inlineButton("◀️ Назад", prefix+"overview")})
		return sendOrEditTelegram(token, adminID, messageID, "Выберите значение: "+unit, inlineKeyboard(rows...)), true
	case strings.HasPrefix(action, "custom_"):
		e.custom = strings.TrimPrefix(action, "custom_")
		unit := "Мбит/с"
		if strings.HasPrefix(e.custom, "quota") {
			unit = "ГБ"
		}
		return sendOrEditTelegram(token, adminID, messageID, "Введите значение в "+unit+". 0 — без ограничений.", inlineKeyboard([]map[string]interface{}{inlineButton("◀️ Назад", prefix+"overview")})), true
	case strings.HasPrefix(action, "set_"):
		parts := strings.SplitN(strings.TrimPrefix(action, "set_"), "_", 2)
		if len(parts) == 2 {
			if err := e.set(parts[0], parts[1]); err != nil {
				return e.show(token, adminID, messageID, "\n❌ "+err.Error()), true
			}
		}
	}
	return e.show(token, adminID, messageID, ""), true
}

func (e *botLimitEditor) set(field, value string) error {
	n, err := parseClientLimitInput(value, field)
	if err != nil {
		return err
	}
	switch field {
	case "quota":
		e.draft.QuotaBytes = n
	case "quotad":
		e.draft.DownloadQuotaBytes = n
	case "quotau":
		e.draft.UploadQuotaBytes = n
	case "down":
		e.draft.DownloadKbps = n
	case "up":
		e.draft.UploadKbps = n
	default:
		return fmt.Errorf("неверное поле")
	}
	return nil
}

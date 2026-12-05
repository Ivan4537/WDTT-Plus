package main

import (
	"encoding/json"
	"errors"
	"strings"
	"time"
)

const (
	clientTransferFormat  = "wdtt-plus-client"
	clientTransferVersion = 1
)

type clientTransferPayload struct {
	Limits      *ClientLimits `json:"limits,omitempty"`
	Format      string        `json:"format"`
	Version     int           `json:"version"`
	CreatedAt   int64         `json:"created_at"`
	Password    string        `json:"password"`
	Label       string        `json:"label,omitempty"`
	VkHash      string        `json:"vk_hash,omitempty"`
	ExpiresAt   int64         `json:"expires_at"`
	Deactivated bool          `json:"deactivated"`
}

func encodeClientTransfer(password string, entry *PasswordEntry) (string, error) {
	password, err := normalizeClientPassword(password)
	if err != nil {
		return "", err
	}
	if entry == nil {
		return "", errors.New("данные клиента не найдены")
	}
	payload := clientTransferPayload{
		Format:      clientTransferFormat,
		Version:     clientTransferVersion,
		CreatedAt:   time.Now().UnixMilli(),
		Password:    password,
		Label:       normalizePasswordLabel(entry.Label),
		VkHash:      strings.TrimSpace(entry.VkHash),
		ExpiresAt:   entry.ExpiresAt,
		Deactivated: entry.IsDeactivated,
	}
	if entry.Limits.split() || entry.Limits.DownloadUsedBytes != 0 || entry.Limits.UploadUsedBytes != 0 || entry.Limits.DownloadQuotaBytes != 0 || entry.Limits.UploadQuotaBytes != 0 || entry.Limits.QuotaBytes != 0 || entry.Limits.DownloadKbps != 0 || entry.Limits.UploadKbps != 0 || entry.Limits.UsedBytes != 0 || entry.Limits.QuotaHeld {
		limits := entry.Limits
		limits.Events = nil
		payload.Version, payload.Limits = 2, &limits
		if limits.split() || limits.DownloadUsedBytes != 0 || limits.UploadUsedBytes != 0 || limits.DownloadQuotaBytes != 0 || limits.UploadQuotaBytes != 0 {
			payload.Version = 3
		}
	}
	if payload.VkHash != "" {
		normalized, err := normalizeTransferVKHashes(payload.VkHash)
		if err != nil {
			return "", err
		}
		payload.VkHash = normalized
	}
	data, err := json.Marshal(payload)
	if err != nil {
		return "", err
	}
	return string(data), nil
}

func decodeClientTransfer(value string) (clientTransferPayload, error) {
	var payload clientTransferPayload
	if err := json.Unmarshal([]byte(strings.TrimSpace(value)), &payload); err != nil {
		return payload, errors.New("данные клиента повреждены или имеют неверный формат")
	}
	if payload.Format != clientTransferFormat {
		return payload, errors.New("это не перенос клиента WDTT Plus")
	}
	if payload.Version != clientTransferVersion && payload.Version != 2 && payload.Version != 3 {
		return payload, errors.New("версия переноса клиента не поддерживается")
	}
	if payload.Version >= 2 && payload.Limits == nil {
		return payload, errors.New("в переносе отсутствуют ограничения клиента")
	}
	if payload.Limits != nil {
		if clientStateVersion(*payload.Limits) == 2 && payload.Version < 3 {
			return payload, errors.New("направленные квоты требуют версию переноса 3")
		}
		if err := payload.Limits.validate(); err != nil {
			return payload, err
		}
	}
	password, err := normalizeClientPassword(payload.Password)
	if err != nil {
		return payload, err
	}
	payload.Password = password
	payload.Label = normalizePasswordLabel(payload.Label)
	if len(payload.VkHash) > 4096 || strings.ContainsAny(payload.VkHash, "\x00\r") {
		return payload, errors.New("поле VK-хешей повреждено")
	}
	if strings.TrimSpace(payload.VkHash) != "" {
		normalized, err := normalizeTransferVKHashes(payload.VkHash)
		if err != nil {
			return payload, err
		}
		payload.VkHash = normalized
	}
	if payload.ExpiresAt < 0 {
		return payload, errors.New("в переносе указан некорректный срок")
	}
	if payload.ExpiresAt > 0 && payload.ExpiresAt <= time.Now().Unix() {
		return payload, errors.New("срок переносимого клиента уже истёк")
	}
	return payload, nil
}

func normalizeTransferVKHashes(value string) (string, error) {
	normalized, err := normalizeVKHashesInput(value)
	if err != nil {
		return "", err
	}
	for _, hash := range strings.Split(normalized, ",") {
		if len(hash) < 16 {
			return "", errors.New("VK-хеши в переносе имеют неверный формат")
		}
	}
	return normalized, nil
}

func transferClientLimits(payload clientTransferPayload) ClientLimits {
	if payload.Limits == nil {
		return ClientLimits{}
	}
	limits := *payload.Limits
	limits.checkpoint()
	limits.Revision = 0
	limits.Events = nil
	return limits
}

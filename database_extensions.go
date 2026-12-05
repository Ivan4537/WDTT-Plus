package main

import (
	"encoding/json"
	"reflect"
	"strings"
	"sync"
)

var databaseJSONFields sync.Map

func knownDatabaseFields(value any) map[string]bool {
	t := reflect.TypeOf(value)
	if t.Kind() == reflect.Pointer {
		t = t.Elem()
	}
	if cached, ok := databaseJSONFields.Load(t); ok {
		return cached.(map[string]bool)
	}
	fields := make(map[string]bool)
	for i := 0; i < t.NumField(); i++ {
		name := strings.Split(t.Field(i).Tag.Get("json"), ",")[0]
		if name != "" && name != "-" {
			fields[name] = true
		}
	}
	databaseJSONFields.Store(t, fields)
	return fields
}

// Unknown compatible JSON fields survive read-modify-write on the server.
// They stay attached to their record, so a deletion/rename cannot resurrect
// a record or accidentally attach its extension to another client's entry.
func decodeDatabaseFields(data []byte, value any) (map[string]json.RawMessage, error) {
	if err := json.Unmarshal(data, value); err != nil {
		return nil, err
	}
	var fields map[string]json.RawMessage
	if err := json.Unmarshal(data, &fields); err != nil {
		return nil, err
	}
	for name := range knownDatabaseFields(value) {
		delete(fields, name)
	}
	if len(fields) == 0 {
		return nil, nil
	}
	return fields, nil
}

func encodeDatabaseFields(value any, extra map[string]json.RawMessage) ([]byte, error) {
	data, err := json.Marshal(value)
	if err != nil || len(extra) == 0 {
		return data, err
	}
	var fields map[string]json.RawMessage
	if err := json.Unmarshal(data, &fields); err != nil {
		return nil, err
	}
	known := knownDatabaseFields(value)
	for name, data := range extra {
		// A real field, including an omitted zero value, always wins.
		if !known[name] {
			fields[name] = data
		}
	}
	return json.Marshal(fields)
}

func (value *Database) UnmarshalJSON(data []byte) error {
	type plain Database
	var decoded plain
	extra, err := decodeDatabaseFields(data, &decoded)
	if err != nil {
		return err
	}
	*value = Database(decoded)
	value.ExtraFields = extra
	return nil
}
func (value Database) MarshalJSON() ([]byte, error) {
	type plain Database
	return encodeDatabaseFields(plain(value), value.ExtraFields)
}

func (value *ClientDevice) UnmarshalJSON(data []byte) error {
	type plain ClientDevice
	var decoded plain
	extra, err := decodeDatabaseFields(data, &decoded)
	if err != nil {
		return err
	}
	*value = ClientDevice(decoded)
	value.ExtraFields = extra
	return nil
}
func (value ClientDevice) MarshalJSON() ([]byte, error) {
	type plain ClientDevice
	return encodeDatabaseFields(plain(value), value.ExtraFields)
}

func (value *PasswordEntry) UnmarshalJSON(data []byte) error {
	type plain PasswordEntry
	var decoded plain
	extra, err := decodeDatabaseFields(data, &decoded)
	if err != nil {
		return err
	}
	*value = PasswordEntry(decoded)
	value.ExtraFields = extra
	return nil
}
func (value PasswordEntry) MarshalJSON() ([]byte, error) {
	type plain PasswordEntry
	return encodeDatabaseFields(plain(value), value.ExtraFields)
}

func (value *AdminProfileEntry) UnmarshalJSON(data []byte) error {
	type plain AdminProfileEntry
	var decoded plain
	extra, err := decodeDatabaseFields(data, &decoded)
	if err != nil {
		return err
	}
	*value = AdminProfileEntry(decoded)
	value.ExtraFields = extra
	return nil
}
func (value AdminProfileEntry) MarshalJSON() ([]byte, error) {
	type plain AdminProfileEntry
	return encodeDatabaseFields(plain(value), value.ExtraFields)
}

func (value *TrafficImport) UnmarshalJSON(data []byte) error {
	type plain TrafficImport
	var decoded plain
	extra, err := decodeDatabaseFields(data, &decoded)
	if err != nil {
		return err
	}
	*value = TrafficImport(decoded)
	value.ExtraFields = extra
	return nil
}
func (value TrafficImport) MarshalJSON() ([]byte, error) {
	type plain TrafficImport
	return encodeDatabaseFields(plain(value), value.ExtraFields)
}

func (value *TrafficBucket) UnmarshalJSON(data []byte) error {
	type plain TrafficBucket
	var decoded plain
	extra, err := decodeDatabaseFields(data, &decoded)
	if err != nil {
		return err
	}
	*value = TrafficBucket(decoded)
	value.ExtraFields = extra
	return nil
}
func (value TrafficBucket) MarshalJSON() ([]byte, error) {
	type plain TrafficBucket
	return encodeDatabaseFields(plain(value), value.ExtraFields)
}

func (value *BindHistoryEntry) UnmarshalJSON(data []byte) error {
	type plain BindHistoryEntry
	var decoded plain
	extra, err := decodeDatabaseFields(data, &decoded)
	if err != nil {
		return err
	}
	*value = BindHistoryEntry(decoded)
	value.ExtraFields = extra
	return nil
}
func (value BindHistoryEntry) MarshalJSON() ([]byte, error) {
	type plain BindHistoryEntry
	return encodeDatabaseFields(plain(value), value.ExtraFields)
}

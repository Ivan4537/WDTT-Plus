package com.wdtt.plus

// Revision belongs to the persisted transaction, not to a UI timestamp. It lets
// the UI ignore delayed intermediate emissions during rapid on/off/on changes.
data class SavedUiSetting<T>(val value: T, val revision: Long)

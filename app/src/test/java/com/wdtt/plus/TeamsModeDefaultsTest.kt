package com.wdtt.plus

import androidx.datastore.preferences.core.booleanPreferencesKey
import androidx.datastore.preferences.core.mutablePreferencesOf
import androidx.datastore.preferences.core.stringPreferencesKey
import org.junit.Assert.*
import org.junit.Test

class TeamsModeDefaultsTest {
    @Test fun cleanInstallDefaultsToTeamsInEverySlot() {
        val prefs = mutablePreferencesOf()
        SettingsStore.initializeTeamsModeDefaults(prefs)
        for (profile in 0..2) assertTrue(SettingsStore.teamsEnabledInPreferences(prefs, profile))
    }

    @Test fun updatePreservesConfiguredLegacyProfilesAndAccountIdentity() {
        val prefs = mutablePreferencesOf(
            stringPreferencesKey("peer") to "example.test:56000",
            stringPreferencesKey("local_continuation_id_1") to "fixture-account-owner",
        )
        SettingsStore.initializeTeamsModeDefaults(prefs)
        assertFalse(SettingsStore.teamsEnabledInPreferences(prefs, 0))
        assertFalse(SettingsStore.teamsEnabledInPreferences(prefs, 1))
        assertTrue(SettingsStore.teamsEnabledInPreferences(prefs, 2))
        assertEquals("fixture-account-owner", prefs[stringPreferencesKey("local_continuation_id_1")])
    }

    @Test fun explicitModeChoiceIsPreservedAndMigrationIsNotReapplied() {
        val key = booleanPreferencesKey("vk_teams_enabled")
        val prefs = mutablePreferencesOf(key to false, booleanPreferencesKey("vk_teams_enabled_1") to true)
        SettingsStore.initializeTeamsModeDefaults(prefs)
        assertFalse(SettingsStore.teamsEnabledInPreferences(prefs, 0))
        assertTrue(SettingsStore.teamsEnabledInPreferences(prefs, 1))
        prefs[key] = true
        SettingsStore.initializeTeamsModeDefaults(prefs)
        assertTrue(SettingsStore.teamsEnabledInPreferences(prefs, 0))
    }

    @Test fun clearingAProfileRestoresTheNewDefaultWithoutTouchingOtherSlots() {
        val prefs = mutablePreferencesOf(stringPreferencesKey("peer") to "example.test:56000")
        SettingsStore.initializeTeamsModeDefaults(prefs)
        SettingsStore.resetProfilePreferences(prefs, 0)
        prefs[stringPreferencesKey("peer")] = "new.example.test:56000"
        SettingsStore.initializeTeamsModeDefaults(prefs)
        assertTrue(SettingsStore.teamsEnabledInPreferences(prefs, 0))
        assertTrue(SettingsStore.teamsEnabledInPreferences(prefs, 1))
    }

    @Test fun clearingAProfileResetsOnlyItsAccountNotice() {
        val keys = (0..2).map { booleanPreferencesKey("vk_account_mode_notice_seen" + if (it == 0) "" else "_$it") }
        val prefs = mutablePreferencesOf(*keys.map { it to true }.toTypedArray())
        SettingsStore.resetProfilePreferences(prefs, 1)
        assertEquals(true, prefs[keys[0]])
        assertNull(prefs[keys[1]])
        assertEquals(true, prefs[keys[2]])
    }
}

package com.winkvpn.android

import org.junit.Assert.assertEquals
import org.junit.Test

class AppThemeTest {
    @Test fun savedThemeIdsRoundTripAndMigrateLegacyThemes() {
        for (theme in AppTheme.values()) {
            assertEquals(theme, AppTheme.fromId(theme.id))
        }
        assertEquals(AppTheme.LIGHT, AppTheme.DARK.toggled())
        assertEquals(AppTheme.DARK, AppTheme.LIGHT.toggled())

        // Legacy saved theme IDs cleanly migrate into Dark / Light Liquid Glass
        assertEquals(AppTheme.DARK, AppTheme.fromId("glass"))
        assertEquals(AppTheme.DARK, AppTheme.fromId("quantum"))
        assertEquals(AppTheme.DARK, AppTheme.fromId("kirby"))
        assertEquals(AppTheme.DARK, AppTheme.fromId("unknown"))
        assertEquals(AppTheme.LIGHT, AppTheme.fromId("light"))
        assertEquals(AppTheme.LIGHT, AppTheme.fromId("silver"))
        assertEquals(AppTheme.LIGHT, AppTheme.fromId("switch"))
    }
}

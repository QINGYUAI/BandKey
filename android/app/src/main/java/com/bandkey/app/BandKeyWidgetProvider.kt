package com.bandkey.app

import android.app.PendingIntent
import android.appwidget.AppWidgetManager
import android.appwidget.AppWidgetProvider
import android.os.Bundle
import android.content.ComponentName
import android.content.Context
import android.content.Intent
import android.content.res.Configuration
import android.util.Log
import android.widget.RemoteViews
import android.widget.Toast
import androidx.compose.ui.graphics.toArgb
import java.text.SimpleDateFormat
import java.util.Date
import java.util.Locale

class BandKeyWidgetProvider : AppWidgetProvider() {

    companion object {
        const val ACTION_TOGGLE_NFC_AUTO = "com.bandkey.app.widget.TOGGLE_NFC_AUTO"

        private const val RC_UNLOCK = 4101
        private const val RC_OPEN = 4102
        private const val RC_TOGGLE = 4103

        fun refresh(context: Context) {
            val appContext = context.applicationContext
            val manager = AppWidgetManager.getInstance(appContext)
            listOf(
                BandKeyWidgetProvider::class.java,
                BandKeyMiuiWidgetProvider::class.java
            ).forEach { providerClass ->
                val component = ComponentName(appContext, providerClass)
                val miui = providerClass == BandKeyMiuiWidgetProvider::class.java
                manager.getAppWidgetIds(component).forEach { widgetId ->
                    updateWidget(appContext, manager, widgetId, miui)
                }
            }
        }

        internal fun updateWidget(
            context: Context,
            manager: AppWidgetManager,
            widgetId: Int,
            miui: Boolean = false
        ) {
            val options = runCatching { manager.getAppWidgetOptions(widgetId) }.getOrNull()
            val minWidth = options?.getInt(AppWidgetManager.OPTION_APPWIDGET_MIN_WIDTH) ?: 0
            val minHeight = options?.getInt(AppWidgetManager.OPTION_APPWIDGET_MIN_HEIGHT) ?: 0
            val maxWidth = options?.getInt(AppWidgetManager.OPTION_APPWIDGET_MAX_WIDTH) ?: 0
            val maxHeight = options?.getInt(AppWidgetManager.OPTION_APPWIDGET_MAX_HEIGHT) ?: 0
            val portrait = context.resources.configuration.orientation ==
                Configuration.ORIENTATION_PORTRAIT
            val currentWidth = when {
                portrait && minWidth > 0 -> minWidth
                !portrait && maxWidth > 0 -> maxWidth
                minWidth > 0 -> minWidth
                else -> maxWidth
            }
            val currentHeight = when {
                portrait && maxHeight > 0 -> maxHeight
                !portrait && minHeight > 0 -> minHeight
                maxHeight > 0 -> maxHeight
                else -> minHeight
            }
            val themePreferences = context.getSharedPreferences("bandkey", Context.MODE_PRIVATE)
            val theme = BkTheme.fromPreference(themePreferences.getString("ui_theme", null))
            Bk.selectTheme(theme)
            val drawables = widgetThemeDrawables(theme, miui)

            val layoutId = layoutForSize(currentWidth, currentHeight)
            val mini = layoutId == R.layout.widget_bandkey_mini
            val small = layoutId == R.layout.widget_bandkey_small
            Log.d(
                "BandKeyWidget",
                "update widget=$widgetId min=${minWidth}x$minHeight " +
                    "max=${maxWidth}x$maxHeight " +
                    "current=${currentWidth}x$currentHeight layout=$layoutId"
            )
            val views = RemoteViews(context.packageName, layoutId)
            applyWidgetTheme(views, drawables)
            val pairing = runCatching { PairingStore(context).load() }.getOrNull()
            val nfcCount = runCatching { NfcKeyStore(context).load().size }.getOrDefault(0)
            val nfcAuto = BackgroundUnlock.isNfcAutoUnlockEnabled(context)
            val config = BackgroundUnlock.config(context)
            val paired = pairing != null && pairing.deviceId.isNotBlank()

            val compact = mini || small
            views.setTextViewText(
                R.id.widget_device,
                when {
                    paired && compact -> "已配对"
                    paired -> {
                        "已配对 · ${pairing?.deviceName?.ifBlank { config.deviceName } ?: config.deviceName}"
                    }
                    else -> "未配对"
                }
            )
            views.setTextViewText(R.id.widget_badge_on, "就绪")
            views.setTextViewText(R.id.widget_badge_off, "待设置")
            val showBadge = !mini && (!small || currentWidth >= 150)
            val showReadyBadge = paired && showBadge
            val showSetupBadge = !paired && showBadge
            views.setViewVisibility(
                R.id.widget_badge_on,
                if (showReadyBadge) android.view.View.VISIBLE else android.view.View.GONE
            )
            views.setViewVisibility(
                R.id.widget_badge_off,
                if (showSetupBadge) android.view.View.VISIBLE else android.view.View.GONE
            )

            val toggleVisible = !mini && (!small || currentHeight >= 170)
            views.setTextViewText(
                R.id.widget_nfc,
                if (toggleVisible) {
                    "NFC 钥匙 $nfcCount 张"
                } else {
                    "NFC ${if (nfcAuto) "开" else "关"} · 钥匙 $nfcCount 张"
                }
            )

            val unlockPrefs = BackgroundUnlock.prefs(context)
            val lastMessage = unlockPrefs.getString(BackgroundUnlock.KEY_LAST_MESSAGE, null)
            val lastAt = unlockPrefs.getLong(BackgroundUnlock.KEY_LAST_AT, 0L)
            views.setTextViewText(
                R.id.widget_last,
                if (!lastMessage.isNullOrBlank()) {
                    "上次 ${formatTime(lastAt)} · ${lastMessage.take(34)}"
                } else {
                    "等待下一次解锁"
                }
            )
            if (mini) {
                views.setViewVisibility(
                    R.id.widget_nfc,
                    if (currentHeight >= 96) android.view.View.VISIBLE else android.view.View.GONE
                )
                views.setViewVisibility(R.id.widget_last, android.view.View.GONE)
            } else if (small) {
                views.setViewVisibility(R.id.widget_nfc, android.view.View.VISIBLE)
                views.setViewVisibility(
                    R.id.widget_last,
                    if (currentHeight >= 128) android.view.View.VISIBLE else android.view.View.GONE
                )
                views.setViewVisibility(
                    R.id.widget_secondary,
                    if (currentHeight >= 170) android.view.View.VISIBLE else android.view.View.GONE
                )
                views.setViewVisibility(
                    R.id.widget_center,
                    if (currentHeight >= 200) android.view.View.VISIBLE else android.view.View.GONE
                )
            }

            views.setTextViewText(
                R.id.widget_unlock,
                when {
                    mini && paired -> "解锁"
                    mini -> "配对"
                    paired -> "一键解锁"
                    else -> "去完成配对"
                }
            )
            views.setTextViewText(
                R.id.widget_toggle,
                if (compact) {
                    "NFC ${if (nfcAuto) "开" else "关"}"
                } else {
                    "NFC 自动：${if (nfcAuto) "开" else "关"}"
                }
            )
            views.setTextColor(
                R.id.widget_toggle,
                if (nfcAuto) Bk.Good.toArgb() else Bk.Muted.toArgb()
            )

            views.setOnClickPendingIntent(
                R.id.widget_unlock,
                PendingIntent.getActivity(
                    context,
                    RC_UNLOCK,
                    Intent(
                        context,
                        if (paired) QuickUnlockActivity::class.java else MainActivity::class.java
                    ).apply {
                        addFlags(Intent.FLAG_ACTIVITY_NEW_TASK or Intent.FLAG_ACTIVITY_CLEAR_TOP)
                        if (paired) {
                            putExtra("auto_start", true)
                        }
                    },
                    immutableFlags()
                )
            )
            views.setOnClickPendingIntent(
                R.id.widget_open,
                PendingIntent.getActivity(
                    context,
                    RC_OPEN,
                    Intent(context, MainActivity::class.java).apply {
                        addFlags(Intent.FLAG_ACTIVITY_NEW_TASK or Intent.FLAG_ACTIVITY_CLEAR_TOP)
                    },
                    immutableFlags()
                )
            )
            views.setOnClickPendingIntent(
                R.id.widget_toggle,
                PendingIntent.getBroadcast(
                    context,
                    RC_TOGGLE,
                    Intent(context, BandKeyWidgetProvider::class.java).apply {
                        action = ACTION_TOGGLE_NFC_AUTO
                    },
                    immutableFlags()
                )
            )

            manager.updateAppWidget(widgetId, views)
        }

        private data class WidgetThemeDrawables(
            val background: Int,
            val primaryButton: Int,
            val secondaryButton: Int,
            val iconBackground: Int,
            val readyBadge: Int,
            val setupBadge: Int,
            val topLine: Int,
            val lockIcon: Int
        )

        private fun widgetThemeDrawables(theme: BkTheme, miui: Boolean) = when (theme) {
            BkTheme.DAWN -> WidgetThemeDrawables(
                background = if (miui) R.drawable.widget_background_miui_dawn else R.drawable.widget_background_dawn,
                primaryButton = R.drawable.widget_button_primary_dawn,
                secondaryButton = R.drawable.widget_button_secondary_dawn,
                iconBackground = R.drawable.widget_icon_bg_dawn,
                readyBadge = R.drawable.widget_pill_on_dawn,
                setupBadge = R.drawable.widget_pill_off_dawn,
                topLine = R.drawable.widget_top_line_dawn,
                lockIcon = R.drawable.ic_widget_lock_dawn
            )
            BkTheme.BLUEPRINT -> WidgetThemeDrawables(
                background = if (miui) R.drawable.widget_background_miui_blueprint else R.drawable.widget_background_blueprint,
                primaryButton = R.drawable.widget_button_primary_blueprint,
                secondaryButton = R.drawable.widget_button_secondary_blueprint,
                iconBackground = R.drawable.widget_icon_bg_blueprint,
                readyBadge = R.drawable.widget_pill_on_blueprint,
                setupBadge = R.drawable.widget_pill_off_blueprint,
                topLine = R.drawable.widget_top_line_blueprint,
                lockIcon = R.drawable.ic_widget_lock_blueprint
            )
            else -> WidgetThemeDrawables(
                background = if (miui) R.drawable.widget_background_miui else R.drawable.widget_background,
                primaryButton = R.drawable.widget_button_primary,
                secondaryButton = R.drawable.widget_button_secondary,
                iconBackground = R.drawable.widget_icon_bg,
                readyBadge = R.drawable.widget_pill_on,
                setupBadge = R.drawable.widget_pill_off,
                topLine = R.drawable.widget_top_line,
                lockIcon = R.drawable.ic_widget_lock
            )
        }

        private fun applyWidgetTheme(views: RemoteViews, drawables: WidgetThemeDrawables) {
            views.setInt(android.R.id.background, "setBackgroundResource", drawables.background)
            views.setInt(R.id.widget_top_line, "setBackgroundResource", drawables.topLine)
            views.setInt(R.id.widget_icon_primary, "setBackgroundResource", drawables.iconBackground)
            views.setInt(R.id.widget_icon_center, "setBackgroundResource", drawables.iconBackground)
            views.setImageViewResource(R.id.widget_lock_primary, drawables.lockIcon)
            views.setImageViewResource(R.id.widget_lock_center, drawables.lockIcon)
            views.setInt(R.id.widget_unlock, "setBackgroundResource", drawables.primaryButton)
            views.setInt(R.id.widget_open, "setBackgroundResource", drawables.secondaryButton)
            views.setInt(R.id.widget_toggle, "setBackgroundResource", drawables.secondaryButton)
            views.setInt(R.id.widget_badge_on, "setBackgroundResource", drawables.readyBadge)
            views.setInt(R.id.widget_badge_off, "setBackgroundResource", drawables.setupBadge)

            views.setTextColor(R.id.widget_brand, Bk.Mint.toArgb())
            views.setTextColor(R.id.widget_secure_label, Bk.Mint.toArgb())
            views.setTextColor(R.id.widget_device, Bk.Text.toArgb())
            views.setTextColor(R.id.widget_badge_on, Bk.Good.toArgb())
            views.setTextColor(R.id.widget_badge_off, Bk.Amber.toArgb())
            views.setTextColor(R.id.widget_nfc, Bk.Muted.toArgb())
            views.setTextColor(R.id.widget_last, Bk.Dim.toArgb())
            views.setTextColor(R.id.widget_unlock, Bk.AccentInk.toArgb())
            views.setTextColor(R.id.widget_open, Bk.Text.toArgb())
            views.setTextColor(R.id.widget_toggle, Bk.Muted.toArgb())
        }

        private fun layoutForSize(minWidth: Int, minHeight: Int): Int {
            if (minWidth <= 0 || minHeight <= 0) return R.layout.widget_bandkey
            if (minHeight < 100) return R.layout.widget_bandkey_mini
            if (minHeight < 300 || minWidth < 240) return R.layout.widget_bandkey_small
            if (minWidth >= 360) return R.layout.widget_bandkey_large
            return R.layout.widget_bandkey
        }

        private fun immutableFlags(): Int =
            PendingIntent.FLAG_UPDATE_CURRENT or PendingIntent.FLAG_IMMUTABLE

        private fun formatTime(epochMillis: Long): String =
            if (epochMillis <= 0L) {
                "--:--"
            } else {
                SimpleDateFormat("HH:mm", Locale.getDefault()).format(Date(epochMillis))
            }
    }

    override fun onUpdate(
        context: Context,
        appWidgetManager: AppWidgetManager,
        appWidgetIds: IntArray
    ) {
        appWidgetIds.forEach { widgetId ->
            updateWidget(context, appWidgetManager, widgetId)
        }
    }

    override fun onReceive(context: Context, intent: Intent) {
        if (intent.action == ACTION_TOGGLE_NFC_AUTO) {
            val enabled = !BackgroundUnlock.isNfcAutoUnlockEnabled(context)
            BackgroundUnlock.setNfcAutoUnlockEnabled(context, enabled)
            refresh(context)
            Toast.makeText(
                context,
                if (enabled) {
                    "已开启 NFC 自动解锁，锁屏时贴卡即可尝试解锁"
                } else {
                    "已关闭 NFC 自动解锁"
                },
                Toast.LENGTH_SHORT
            ).show()
            return
        }
        super.onReceive(context, intent)
    }

    override fun onAppWidgetOptionsChanged(
        context: Context,
        appWidgetManager: AppWidgetManager,
        appWidgetId: Int,
        newOptions: Bundle
    ) {
        super.onAppWidgetOptionsChanged(context, appWidgetManager, appWidgetId, newOptions)
        updateWidget(context, appWidgetManager, appWidgetId)
    }
}

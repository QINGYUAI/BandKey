package com.bandkey.app

import android.Manifest
import android.content.BroadcastReceiver
import android.content.Context
import android.content.Intent
import android.content.IntentFilter
import android.content.pm.PackageManager
import android.os.Build
import android.os.Bundle
import android.os.PowerManager
import android.nfc.NfcAdapter
import android.nfc.Tag
import androidx.activity.ComponentActivity
import androidx.activity.SystemBarStyle
import androidx.activity.compose.setContent
import androidx.activity.enableEdgeToEdge
import androidx.activity.result.contract.ActivityResultContracts

class MainActivity : ComponentActivity(), NfcAdapter.ReaderCallback {

    private val permissionLauncher = registerForActivityResult(
        ActivityResultContracts.RequestMultiplePermissions()
    ) { }
    private var nfcAdapter: NfcAdapter? = null
    @Volatile
    private var nfcTagHandler: ((Tag) -> Unit)? = null
    private var nfcReaderWanted = false
    private var nfcTagDelivered = false
    private var screenReceiverRegistered = false
    private val screenStateReceiver = object : BroadcastReceiver() {
        override fun onReceive(context: Context?, intent: Intent?) {
            when (intent?.action) {
                Intent.ACTION_SCREEN_OFF -> disableNfcReader()
                Intent.ACTION_SCREEN_ON -> {
                    if (nfcReaderWanted && !nfcTagDelivered) {
                        enableNfcReader()
                    }
                }
            }
        }
    }

    override fun onCreate(savedInstanceState: Bundle?) {
        super.onCreate(savedInstanceState)

        val prefs = getSharedPreferences("bandkey", Context.MODE_PRIVATE)
        val savedTheme = BkTheme.fromPreference(prefs.getString("ui_theme", null))
        Bk.selectTheme(savedTheme)
        applySystemBarStyle(savedTheme)
        val savedUrl = prefs.getString("server_url", null)
        val savedMode = prefs.getString("transport_mode", null)
            ?.takeIf { it == "ble" || it == "wifi" }
            ?: "ble"
        val savedDeviceName = prefs.getString("device_name", null) ?: "我的手机"
        val savedUnlockChannel = prefs.getString("unlock_channel", "phone")
            ?.takeIf { it == "phone" || it == "nfc" }
            ?: "phone"
        val savedNfcAutoUnlock = prefs.getBoolean(BackgroundUnlock.KEY_NFC_AUTO_UNLOCK, false)
        nfcAdapter = NfcAdapter.getDefaultAdapter(this)
        ensureBlePermissions()

        setContent {
            BandKeyTheme(Bk.theme) {
                BandKeyScreen(
                    initialMode = savedMode,
                    initialTheme = savedTheme,
                    onThemeChange = { value ->
                        Bk.selectTheme(value)
                        applySystemBarStyle(value)
                        prefs.edit().putString("ui_theme", value.preferenceKey).apply()
                        BandKeyWidgetProvider.refresh(this@MainActivity)
                    },
                    initialUrl = savedUrl.orEmpty(),
                    initialDeviceName = savedDeviceName,
                    initialUnlockChannel = savedUnlockChannel,
                    initialNfcAutoUnlock = savedNfcAutoUnlock,
                    onModeChange = { value ->
                        prefs.edit().putString("transport_mode", value).apply()
                    },
                    onUrlChange = { value ->
                        prefs.edit().putString("server_url", value).apply()
                    },
                    onDeviceNameChange = { value ->
                        prefs.edit().putString("device_name", value).apply()
                    },
                    onUnlockChannelChange = { value ->
                        prefs.edit().putString("unlock_channel", value).apply()
                    },
                    onNfcAutoUnlockChange = { enabled ->
                        BackgroundUnlock.setNfcAutoUnlockEnabled(this@MainActivity, enabled)
                        BandKeyWidgetProvider.refresh(this@MainActivity)
                    },
                    onNeedBlePermissions = { ensureBlePermissions() },
                    nfcAvailabilityProvider = { currentNfcAvailability() },
                    onStartNfcReader = { handler -> startNfcReader(handler) },
                    onStopNfcReader = { stopNfcReader() },
                    onOpenNfcSettings = { openNfcSettings() }
                )
            }
        }
    }

    private fun applySystemBarStyle(theme: BkTheme) {
        val transparent = android.graphics.Color.TRANSPARENT
        val style = if (theme.lightSystemBars) {
            SystemBarStyle.light(transparent, transparent)
        } else {
            SystemBarStyle.dark(transparent)
        }
        enableEdgeToEdge(statusBarStyle = style, navigationBarStyle = style)
    }

    override fun onResume() {
        super.onResume()
        registerScreenReceiver()
        BandKeyWidgetProvider.refresh(this)
        if (nfcReaderWanted &&
            !nfcTagDelivered &&
            getSystemService(PowerManager::class.java)?.isInteractive == true
        ) {
            enableNfcReader()
        }
    }

    override fun onPause() {
        unregisterScreenReceiver()
        disableNfcReader()
        super.onPause()
    }

    override fun onStop() {
        // 息屏或切到后台后必须释放 Reader Mode，否则系统 NFC 分发会被前台读卡器抢占。
        disableNfcReader()
        super.onStop()
    }

    override fun onDestroy() {
        stopNfcReader()
        super.onDestroy()
    }

    override fun onTagDiscovered(tag: Tag) {
        runOnUiThread {
            if (nfcTagDelivered) {
                return@runOnUiThread
            }
            val handler = nfcTagHandler ?: return@runOnUiThread
            nfcTagDelivered = true
            handler(tag)
        }
    }

    private fun startNfcReader(handler: (Tag) -> Unit): NfcAvailability {
        val availability = currentNfcAvailability()
        if (availability != NfcAvailability.READY) {
            return availability
        }
        nfcTagHandler = handler
        nfcReaderWanted = true
        nfcTagDelivered = false
        return if (enableNfcReader()) NfcAvailability.READY else NfcAvailability.DISABLED
    }

    private fun stopNfcReader() {
        nfcReaderWanted = false
        nfcTagHandler = null
        nfcTagDelivered = false
        disableNfcReader()
    }

    private fun currentNfcAvailability(): NfcAvailability {
        val adapter = nfcAdapter ?: return NfcAvailability.UNSUPPORTED
        return if (adapter.isEnabled) NfcAvailability.READY else NfcAvailability.DISABLED
    }

    private fun enableNfcReader(): Boolean {
        val adapter = nfcAdapter ?: return false
        if (!adapter.isEnabled) {
            return false
        }
        return runCatching {
            adapter.enableReaderMode(
                this,
                this,
                // BandKey 使用 NDEF。不能设置 FLAG_READER_SKIP_NDEF_CHECK，
                // 否则系统不会枚举 Ndef / NdefFormatable，所有卡都会被误判为不支持 NDEF。
                NfcAdapter.FLAG_READER_NFC_A or
                    NfcAdapter.FLAG_READER_NFC_B or
                    NfcAdapter.FLAG_READER_NFC_F or
                    NfcAdapter.FLAG_READER_NFC_V,
                null
            )
            true
        }.getOrDefault(false)
    }

    private fun disableNfcReader() {
        runCatching { nfcAdapter?.disableReaderMode(this) }
    }

    private fun registerScreenReceiver() {
        if (screenReceiverRegistered) {
            return
        }
        val filter = IntentFilter().apply {
            addAction(Intent.ACTION_SCREEN_OFF)
            addAction(Intent.ACTION_SCREEN_ON)
        }
        screenReceiverRegistered = runCatching {
            if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.TIRAMISU) {
                registerReceiver(screenStateReceiver, filter, Context.RECEIVER_NOT_EXPORTED)
            } else {
                registerReceiver(screenStateReceiver, filter)
            }
            true
        }.getOrDefault(false)
    }

    private fun unregisterScreenReceiver() {
        if (!screenReceiverRegistered) {
            return
        }
        runCatching { unregisterReceiver(screenStateReceiver) }
        screenReceiverRegistered = false
    }

    private fun openNfcSettings() {
        VendorSettings.openNfcSettings(this)
    }

    private fun ensureBlePermissions() {
        val wanted = if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.S) {
            listOf(Manifest.permission.BLUETOOTH_SCAN, Manifest.permission.BLUETOOTH_CONNECT)
        } else {
            listOf(Manifest.permission.ACCESS_FINE_LOCATION)
        }

        val missing = wanted.filter {
            checkSelfPermission(it) != PackageManager.PERMISSION_GRANTED
        }
        if (missing.isNotEmpty()) {
            permissionLauncher.launch(missing.toTypedArray())
        }
    }
}

package com.revsocksrelay.agent.agent

import android.app.Notification
import android.app.NotificationChannel
import android.app.NotificationManager
import android.app.PendingIntent
import android.app.Service
import android.content.Context
import android.content.Intent
import android.content.pm.ServiceInfo
import android.os.Build
import android.os.IBinder
import android.os.PowerManager
import com.revsocksrelay.agent.R
import com.revsocksrelay.agent.net.NetworkKind
import com.revsocksrelay.agent.net.NetworkProvider
import com.revsocksrelay.agent.ui.MainActivity
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.SupervisorJob
import kotlinx.coroutines.cancel
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.launch
import java.text.SimpleDateFormat
import java.util.Date
import java.util.Locale

data class ProfileStatus(val username: String, val exit: NetworkKind, val status: LinkStatus)

data class AgentState(
    val running: Boolean = false,
    val profiles: List<ProfileStatus> = emptyList(),
)

class AgentService : Service() {

    private val scope = CoroutineScope(SupervisorJob())
    private val links = mutableListOf<AgentLink>()

    private lateinit var networks: NetworkProvider
    private var wakeLock: PowerManager.WakeLock? = null

    override fun onBind(intent: Intent?): IBinder? = null

    override fun onCreate() {
        super.onCreate()
        networks = NetworkProvider(this)
        createChannel()
    }

    override fun onStartCommand(intent: Intent?, flags: Int, startId: Int): Int {
        when (intent?.action) {
            ACTION_STOP -> {
                stopAgent()
                return START_NOT_STICKY
            }

            else -> startAgent()
        }
        return START_STICKY
    }

    private fun startAgent() {
        if (state.value.running) return

        val settings = SettingsStore(this).load()
        val problem = settings.validate()
        if (problem != null) {
            appendLog("Could not start: $problem")
            stopSelf()
            return
        }

        startForegroundNotification(settings)
        acquireWakeLock()

        // Request the networks to be used up front; bring cellular up even while Wi-Fi is on.
        networks.acquire(settings.uplink)
        settings.activeProfiles.forEach { networks.acquire(it.exit) }

        settings.activeProfiles.forEach { profile ->
            val link = AgentLink(
                settings = settings,
                profile = profile,
                networks = networks,
                scope = scope,
                log = { appendLog("[${profile.username}] $it") },
            )
            links += link

            scope.launch {
                link.status.collect { publishState() }
            }

            link.start()
        }

        state.value = AgentState(running = true, profiles = snapshot())
        appendLog("${links.size} profiles started (uplink: ${settings.uplink.label}).")
        publishState()
    }

    private fun stopAgent() {
        appendLog("Stopping...")

        scope.launch {
            links.forEach { it.stop() }
            links.clear()
            networks.releaseAll()

            state.value = AgentState(running = false)
            appendLog("Stopped.")

            releaseWakeLock()
            stopForeground(STOP_FOREGROUND_REMOVE)
            stopSelf()
        }
    }

    override fun onDestroy() {
        releaseWakeLock()
        runCatching { networks.releaseAll() }
        scope.cancel()
        state.value = AgentState(running = false)
        super.onDestroy()
    }

    private fun snapshot(): List<ProfileStatus> =
        links.map { ProfileStatus(it.profile.username, it.profile.exit, it.status.value) }

    private fun publishState() {
        val profiles = snapshot()
        state.value = state.value.copy(profiles = profiles)
        if (state.value.running) updateNotification(profiles)
    }

    // ------------------------------------------------------------ Notification

    private fun createChannel() {
        val channel = NotificationChannel(
            CHANNEL_ID,
            getString(R.string.channel_name),
            NotificationManager.IMPORTANCE_LOW,
        ).apply {
            setShowBadge(false)
            description = "Relay tunnel status"
        }
        getSystemService(NotificationManager::class.java).createNotificationChannel(channel)
    }

    private fun buildNotification(text: String): Notification {
        val open = PendingIntent.getActivity(
            this, 0,
            Intent(this, MainActivity::class.java),
            PendingIntent.FLAG_IMMUTABLE,
        )

        val stop = PendingIntent.getService(
            this, 1,
            Intent(this, AgentService::class.java).setAction(ACTION_STOP),
            PendingIntent.FLAG_IMMUTABLE,
        )

        return Notification.Builder(this, CHANNEL_ID)
            .setContentTitle("RevSocksRelay")
            .setContentText(text)
            .setSmallIcon(R.drawable.ic_notification)
            .setContentIntent(open)
            .setOngoing(true)
            .addAction(Notification.Action.Builder(null, "Stop", stop).build())
            .build()
    }

    private fun startForegroundNotification(settings: Settings) {
        val notification = buildNotification("Connecting - ${settings.serverHost}")

        if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.UPSIDE_DOWN_CAKE) {
            startForeground(NOTIFICATION_ID, notification, ServiceInfo.FOREGROUND_SERVICE_TYPE_SPECIAL_USE)
        } else {
            startForeground(NOTIFICATION_ID, notification)
        }
    }

    private fun updateNotification(profiles: List<ProfileStatus>) {
        val registered = profiles.count { it.status.state == LinkState.REGISTERED }
        val text = when {
            profiles.isEmpty() -> "No profiles"
            registered == profiles.size -> "$registered profiles registered"
            registered > 0 -> "$registered/${profiles.size} registered"
            else -> profiles.first().status.detail.ifBlank { "Connecting" }
        }

        getSystemService(NotificationManager::class.java)
            .notify(NOTIFICATION_ID, buildNotification(text))
    }

    // ------------------------------------------------------------ WakeLock

    private fun acquireWakeLock() {
        if (wakeLock != null) return
        val power = getSystemService(PowerManager::class.java)
        wakeLock = power.newWakeLock(PowerManager.PARTIAL_WAKE_LOCK, "RevSocksRelay::tunnel").apply {
            setReferenceCounted(false)
            acquire()
        }
    }

    private fun releaseWakeLock() {
        runCatching { wakeLock?.takeIf { it.isHeld }?.release() }
        wakeLock = null
    }

    companion object {
        const val ACTION_START = "com.revsocksrelay.agent.START"
        const val ACTION_STOP = "com.revsocksrelay.agent.STOP"

        private const val CHANNEL_ID = "relay-status"
        private const val NOTIFICATION_ID = 1
        private const val MAX_LOG_LINES = 300

        val state = MutableStateFlow(AgentState())

        private val _logs = MutableStateFlow<List<String>>(emptyList())
        val logs: StateFlow<List<String>> = _logs

        private val clock = SimpleDateFormat("HH:mm:ss", Locale.US)

        fun appendLog(message: String) {
            val line = "${clock.format(Date())}  $message"
            _logs.value = (_logs.value + line).takeLast(MAX_LOG_LINES)
        }

        fun start(context: Context) {
            val intent = Intent(context, AgentService::class.java).setAction(ACTION_START)
            context.startForegroundService(intent)
        }

        fun stop(context: Context) {
            val intent = Intent(context, AgentService::class.java).setAction(ACTION_STOP)
            context.startService(intent)
        }
    }
}


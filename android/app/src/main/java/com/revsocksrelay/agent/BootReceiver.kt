package com.revsocksrelay.agent

import android.content.BroadcastReceiver
import android.content.Context
import android.content.Intent
import com.revsocksrelay.agent.agent.AgentService
import com.revsocksrelay.agent.agent.SettingsStore

/** Re-establishes the tunnel after a device reboot, if the user opted in. */
class BootReceiver : BroadcastReceiver() {

    override fun onReceive(context: Context, intent: Intent) {
        if (intent.action != Intent.ACTION_BOOT_COMPLETED) return

        val settings = SettingsStore(context).load()
        if (!settings.autoStart) return
        if (settings.validate() != null) return

        AgentService.start(context)
    }
}

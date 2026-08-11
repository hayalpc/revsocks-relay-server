package com.revsocksrelay.agent.agent

import android.content.Context
import com.revsocksrelay.agent.net.NetworkKind
import org.json.JSONArray
import org.json.JSONObject

data class Profile(
    val enabled: Boolean = true,
    val username: String = "",
    val password: String = "",
    /** The network to use when connecting to the target. */
    val exit: NetworkKind = NetworkKind.CELLULAR,
)

data class Settings(
    val serverHost: String = "",
    val serverPort: Int = 7000,
    /** The network to use when connecting to the main server - the whole tunnel goes out through this. */
    val uplink: NetworkKind = NetworkKind.WIFI,
    val autoStart: Boolean = false,
    val profiles: List<Profile> = listOf(Profile()),
) {
    val activeProfiles: List<Profile> get() = profiles.filter { it.enabled }

    fun validate(): String? {
        if (serverHost.isBlank()) return "Main server address is empty."
        if (serverPort !in 1..65535) return "Invalid port."
        if (activeProfiles.isEmpty()) return "No active profile."

        activeProfiles.forEach {
            if (it.username.isBlank() || it.password.isEmpty())
                return "Username and password cannot be left empty."
        }

        val duplicate = activeProfiles
            .groupBy { it.username.lowercase() }
            .entries.firstOrNull { it.value.size > 1 }

        if (duplicate != null) return "'${duplicate.value.first().username}' is used in more than one profile."

        return null
    }
}

class SettingsStore(context: Context) {

    private val preferences =
        context.applicationContext.getSharedPreferences("agent", Context.MODE_PRIVATE)

    fun load(): Settings {
        val raw = preferences.getString(KEY, null) ?: return Settings()

        return runCatching {
            val json = JSONObject(raw)
            val profilesJson = json.optJSONArray("profiles") ?: JSONArray()

            val profiles = (0 until profilesJson.length()).map { index ->
                val item = profilesJson.getJSONObject(index)
                Profile(
                    enabled = item.optBoolean("enabled", true),
                    username = item.optString("username"),
                    password = item.optString("password"),
                    exit = kindOf(item.optString("exit"), NetworkKind.CELLULAR),
                )
            }

            Settings(
                serverHost = json.optString("serverHost"),
                serverPort = json.optInt("serverPort", 7000),
                uplink = kindOf(json.optString("uplink"), NetworkKind.WIFI),
                autoStart = json.optBoolean("autoStart", false),
                profiles = profiles.ifEmpty { listOf(Profile()) },
            )
        }.getOrElse { Settings() }
    }

    fun save(settings: Settings) {
        val profiles = JSONArray()
        settings.profiles.forEach {
            profiles.put(
                JSONObject()
                    .put("enabled", it.enabled)
                    .put("username", it.username)
                    .put("password", it.password)
                    .put("exit", it.exit.name)
            )
        }

        val json = JSONObject()
            .put("serverHost", settings.serverHost)
            .put("serverPort", settings.serverPort)
            .put("uplink", settings.uplink.name)
            .put("autoStart", settings.autoStart)
            .put("profiles", profiles)

        preferences.edit().putString(KEY, json.toString()).apply()
    }

    private fun kindOf(value: String?, fallback: NetworkKind): NetworkKind =
        NetworkKind.entries.firstOrNull { it.name == value } ?: fallback

    private companion object {
        const val KEY = "settings"
    }
}

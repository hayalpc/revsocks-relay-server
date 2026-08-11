package com.revsocksrelay.agent.ui

import androidx.compose.foundation.background
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.lazy.items
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.shape.CircleShape
import androidx.compose.foundation.verticalScroll
import androidx.compose.material3.Button
import androidx.compose.material3.Card
import androidx.compose.material3.Checkbox
import androidx.compose.material3.DropdownMenu
import androidx.compose.material3.DropdownMenuItem
import androidx.compose.material3.ExperimentalMaterial3Api
import androidx.compose.material3.HorizontalDivider
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.OutlinedButton
import androidx.compose.material3.OutlinedTextField
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.runtime.Composable
import androidx.compose.runtime.collectAsState
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.text.font.FontFamily
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.input.KeyboardType
import androidx.compose.ui.text.input.PasswordVisualTransformation
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import androidx.compose.foundation.text.KeyboardOptions
import com.revsocksrelay.agent.agent.AgentService
import com.revsocksrelay.agent.agent.LinkState
import com.revsocksrelay.agent.agent.Profile
import com.revsocksrelay.agent.agent.ProfileStatus
import com.revsocksrelay.agent.agent.Settings
import com.revsocksrelay.agent.agent.SettingsStore
import com.revsocksrelay.agent.net.NetworkKind

@Composable
fun MainScreen(
    onRequestBatteryExemption: () -> Unit,
    isBatteryExempt: () -> Boolean,
) {
    val context = LocalContext.current
    val store = remember { SettingsStore(context) }

    var settings by remember { mutableStateOf(store.load()) }
    val agentState by AgentService.state.collectAsState()
    val logs by AgentService.logs.collectAsState()

    val running = agentState.running
    var error by remember { mutableStateOf<String?>(null) }
    var batteryExempt by remember { mutableStateOf(isBatteryExempt()) }

    fun update(transform: (Settings) -> Settings) {
        settings = transform(settings).also(store::save)
    }

    Column(
        modifier = Modifier
            .fillMaxSize()
            .verticalScroll(rememberScrollState())
            .padding(16.dp),
        verticalArrangement = Arrangement.spacedBy(12.dp),
    ) {
        Text("RevSocksRelay Agent", style = MaterialTheme.typography.headlineSmall)

        // ---------------------------------------------------------- Server
        Card(Modifier.fillMaxWidth()) {
            Column(Modifier.padding(14.dp), verticalArrangement = Arrangement.spacedBy(10.dp)) {
                Text("Main server", fontWeight = FontWeight.SemiBold)

                OutlinedTextField(
                    value = settings.serverHost,
                    onValueChange = { value -> update { it.copy(serverHost = value.trim()) } },
                    label = { Text("Address") },
                    placeholder = { Text("relay.yourdomain.com") },
                    singleLine = true,
                    enabled = !running,
                    modifier = Modifier.fillMaxWidth(),
                )

                OutlinedTextField(
                    value = settings.serverPort.toString(),
                    onValueChange = { value ->
                        val port = value.filter { it.isDigit() }.take(5).toIntOrNull() ?: 0
                        update { it.copy(serverPort = port) }
                    },
                    label = { Text("Port") },
                    singleLine = true,
                    enabled = !running,
                    keyboardOptions = KeyboardOptions(keyboardType = KeyboardType.Number),
                    modifier = Modifier.width(140.dp),
                )

                NetworkPicker(
                    label = "Uplink network",
                    selected = settings.uplink,
                    enabled = !running,
                    options = listOf(NetworkKind.WIFI, NetworkKind.CELLULAR, NetworkKind.AUTOMATIC),
                    onSelect = { kind -> update { it.copy(uplink = kind) } },
                )

                Text(
                    "All tunnel traffic goes out through this network. Don't pick a metered link.",
                    style = MaterialTheme.typography.bodySmall,
                    color = MaterialTheme.colorScheme.onSurfaceVariant,
                )
            }
        }

        // --------------------------------------------------------- Profiles
        Card(Modifier.fillMaxWidth()) {
            Column(Modifier.padding(14.dp), verticalArrangement = Arrangement.spacedBy(10.dp)) {
                Row(
                    Modifier.fillMaxWidth(),
                    horizontalArrangement = Arrangement.SpaceBetween,
                    verticalAlignment = Alignment.CenterVertically,
                ) {
                    Text("Profiles", fontWeight = FontWeight.SemiBold)
                    if (!running) {
                        TextButton(onClick = {
                            update { it.copy(profiles = it.profiles + Profile()) }
                        }) { Text("Add") }
                    }
                }

                settings.profiles.forEachIndexed { index, profile ->
                    if (index > 0) HorizontalDivider()
                    ProfileEditor(
                        profile = profile,
                        enabled = !running,
                        status = agentState.profiles.firstOrNull { it.username == profile.username },
                        onChange = { changed ->
                            update {
                                it.copy(profiles = it.profiles.toMutableList().apply { this[index] = changed })
                            }
                        },
                        onRemove = if (settings.profiles.size > 1) {
                            {
                                update {
                                    it.copy(profiles = it.profiles.toMutableList().apply { removeAt(index) })
                                }
                            }
                        } else null,
                    )
                }
            }
        }

        // ------------------------------------------------------- Background
        Card(Modifier.fillMaxWidth()) {
            Column(Modifier.padding(14.dp), verticalArrangement = Arrangement.spacedBy(8.dp)) {
                Text("Background", fontWeight = FontWeight.SemiBold)

                Row(verticalAlignment = Alignment.CenterVertically) {
                    Checkbox(
                        checked = settings.autoStart,
                        onCheckedChange = { value -> update { it.copy(autoStart = value) } },
                    )
                    Text("Start automatically on device boot")
                }

                if (!batteryExempt) {
                    Text(
                        "Battery optimization is on. Doze can break a long-running tunnel.",
                        style = MaterialTheme.typography.bodySmall,
                        color = MaterialTheme.colorScheme.error,
                    )
                    OutlinedButton(onClick = {
                        onRequestBatteryExemption()
                        batteryExempt = isBatteryExempt()
                    }) { Text("Request exemption") }
                } else {
                    Text(
                        "Exempt from battery optimization.",
                        style = MaterialTheme.typography.bodySmall,
                        color = MaterialTheme.colorScheme.onSurfaceVariant,
                    )
                }
            }
        }

        error?.let {
            Text(it, color = MaterialTheme.colorScheme.error)
        }

        Button(
            onClick = {
                if (running) {
                    AgentService.stop(context)
                    error = null
                } else {
                    val problem = settings.validate()
                    error = problem
                    if (problem == null) AgentService.start(context)
                }
            },
            modifier = Modifier.fillMaxWidth(),
        ) {
            Text(if (running) "Stop" else "Start")
        }

        // ------------------------------------------------------------- Log
        Text("Log", fontWeight = FontWeight.SemiBold)
        Card(Modifier.fillMaxWidth().height(220.dp)) {
            LazyColumn(
                modifier = Modifier.padding(10.dp),
                reverseLayout = true,
            ) {
                items(logs.asReversed()) { line ->
                    Text(
                        line,
                        fontFamily = FontFamily.Monospace,
                        fontSize = 11.sp,
                        style = MaterialTheme.typography.bodySmall,
                    )
                }
            }
        }
    }
}

@Composable
private fun ProfileEditor(
    profile: Profile,
    enabled: Boolean,
    status: ProfileStatus?,
    onChange: (Profile) -> Unit,
    onRemove: (() -> Unit)?,
) {
    Column(verticalArrangement = Arrangement.spacedBy(8.dp)) {
        Row(
            Modifier.fillMaxWidth(),
            horizontalArrangement = Arrangement.SpaceBetween,
            verticalAlignment = Alignment.CenterVertically,
        ) {
            Row(verticalAlignment = Alignment.CenterVertically) {
                Checkbox(
                    checked = profile.enabled,
                    enabled = enabled,
                    onCheckedChange = { onChange(profile.copy(enabled = it)) },
                )
                Text("Enabled")
            }

            if (enabled && onRemove != null) {
                TextButton(onClick = onRemove) { Text("Remove") }
            }
        }

        OutlinedTextField(
            value = profile.username,
            onValueChange = { onChange(profile.copy(username = it.trim())) },
            label = { Text("Username") },
            singleLine = true,
            enabled = enabled,
            modifier = Modifier.fillMaxWidth(),
        )

        OutlinedTextField(
            value = profile.password,
            onValueChange = { onChange(profile.copy(password = it)) },
            label = { Text("Password") },
            singleLine = true,
            enabled = enabled,
            visualTransformation = PasswordVisualTransformation(),
            modifier = Modifier.fillMaxWidth(),
        )

        NetworkPicker(
            label = "Exit network",
            selected = profile.exit,
            enabled = enabled,
            options = listOf(NetworkKind.CELLULAR, NetworkKind.WIFI, NetworkKind.AUTOMATIC),
            onSelect = { onChange(profile.copy(exit = it)) },
        )

        status?.let { StatusRow(it) }
    }
}

@Composable
private fun StatusRow(status: ProfileStatus) {
    val color = when (status.status.state) {
        LinkState.REGISTERED -> Color(0xFF28AA46)
        LinkState.REJECTED, LinkState.ERROR -> Color(0xFFCD372D)
        LinkState.CONNECTING, LinkState.RECONNECTING -> Color(0xFFE1A51E)
        LinkState.STOPPED -> Color(0xFF969BA0)
    }

    val label = when (status.status.state) {
        LinkState.STOPPED -> "Stopped"
        LinkState.CONNECTING -> "Connecting"
        LinkState.REGISTERED -> "Registered"
        LinkState.RECONNECTING -> "Will reconnect"
        LinkState.REJECTED -> "Rejected"
        LinkState.ERROR -> "Error"
    }

    Row(verticalAlignment = Alignment.CenterVertically) {
        Box(
            Modifier
                .size(10.dp)
                .clip(CircleShape)
                .background(color)
        )
        Spacer(Modifier.width(8.dp))
        Column {
            Text(
                "$label - pool ${status.status.idleWorkers}, sessions ${status.status.sessions}",
                style = MaterialTheme.typography.bodySmall,
            )
            if (status.status.detail.isNotBlank()) {
                Text(
                    status.status.detail,
                    style = MaterialTheme.typography.bodySmall,
                    color = MaterialTheme.colorScheme.onSurfaceVariant,
                )
            }
        }
    }
}

@OptIn(ExperimentalMaterial3Api::class)
@Composable
private fun NetworkPicker(
    label: String,
    selected: NetworkKind,
    enabled: Boolean,
    options: List<NetworkKind>,
    onSelect: (NetworkKind) -> Unit,
) {
    var expanded by remember { mutableStateOf(false) }

    Column {
        Text(label, style = MaterialTheme.typography.bodySmall)
        Box {
            OutlinedButton(
                onClick = { expanded = true },
                enabled = enabled,
            ) {
                Text(selected.label)
            }

            DropdownMenu(expanded = expanded, onDismissRequest = { expanded = false }) {
                options.forEach { option ->
                    DropdownMenuItem(
                        text = { Text(option.label) },
                        onClick = {
                            onSelect(option)
                            expanded = false
                        },
                    )
                }
            }
        }
    }
}

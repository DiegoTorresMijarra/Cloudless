package app.devicecloud.backup.bridge

import android.app.Activity
import android.content.Context
import app.devicecloud.backup.R

/** Native dialog that shows the hosts the app will talk to (app-android.md §3.4). */
class NativeServerConfirmation(private val activity: () -> Activity?) : ServerConfirmation {
    override suspend fun confirm(servers: List<ServerToConfirm>): Boolean = askNatively(
        activity(),
        R.string.server_confirmation_title,
        { it.getString(R.string.server_confirmation_message, lines(it, servers)) },
        R.string.server_confirmation_accept,
        R.string.server_confirmation_cancel,
    )

    private fun lines(context: Context, servers: List<ServerToConfirm>): String =
        servers.withIndex().joinToString("\n") { (index, server) ->
            val line = if (index == 0) {
                if (server.responded) R.string.server_primary else R.string.server_primary_unchecked
            } else {
                if (server.responded) R.string.server_alternative else R.string.server_alternative_unchecked
            }
            context.getString(line, server.authority)
        }
}

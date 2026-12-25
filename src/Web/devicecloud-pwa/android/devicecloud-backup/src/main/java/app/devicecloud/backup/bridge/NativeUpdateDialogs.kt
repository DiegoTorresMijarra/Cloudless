package app.devicecloud.backup.bridge

import android.app.Activity
import android.content.Intent
import android.net.Uri
import android.provider.Settings
import app.devicecloud.backup.R
import app.devicecloud.engine.update.UpdateOffer

class NativeUpdateDialogs(private val activity: () -> Activity?) : UpdateDialogs {
    override suspend fun confirmInstall(offer: UpdateOffer): Boolean {
        val screen = activity() ?: return false
        return askNatively(
            screen,
            R.string.update_confirmation_title,
            screen.getString(R.string.update_confirmation_message, offer.version),
            R.string.update_confirmation_accept,
            R.string.server_confirmation_cancel,
        )
    }

    override suspend fun explainUnknownSources() {
        val screen = activity() ?: return
        val accepted = askNatively(
            screen,
            R.string.unknown_sources_title,
            screen.getString(R.string.unknown_sources_message),
            R.string.unknown_sources_accept,
            R.string.server_confirmation_cancel,
        )
        if (!accepted) return
        screen.runOnUiThread {
            screen.startActivity(
                Intent(Settings.ACTION_MANAGE_UNKNOWN_APP_SOURCES, Uri.parse("package:${screen.packageName}")),
            )
        }
    }
}

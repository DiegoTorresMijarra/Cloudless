package app.devicecloud.backup.bridge

import android.app.Activity
import app.devicecloud.engine.update.UpdateOffer

class NativeUpdateDialogs(private val activity: () -> Activity?) : UpdateDialogs {
    override suspend fun confirmInstall(offer: UpdateOffer): Boolean = false

    override suspend fun explainUnknownSources() = Unit
}

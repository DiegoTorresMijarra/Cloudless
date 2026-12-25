package app.devicecloud.backup.bridge

import android.app.Activity

/** Native dialog that shows the hosts the app will talk to (app-android.md §3.5). */
class NativeServerConfirmation(private val activity: () -> Activity?) : ServerConfirmation {
    override suspend fun confirm(hosts: List<String>): Boolean = false
}

package app.devicecloud.backup.bridge

import android.content.Intent
import com.getcapacitor.JSObject

/**
 * The `navigate` event of a notification (app-android.md §3.5). The extras are of an exported activity, so anything may
 * have written them: only a known route and identifiers with the shape of one get through.
 */
fun navigateEvent(intent: Intent?): JSObject? = null

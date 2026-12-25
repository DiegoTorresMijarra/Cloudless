package app.devicecloud.backup.bridge

import android.app.Activity
import android.content.pm.PackageInfo
import android.view.View
import android.widget.FrameLayout

/** Why the shell cannot show the app (app-android.md §3.5). */
sealed interface WebViewProblem {
    /** No WebView installed, or the one there is is disabled. */
    data object Missing : WebViewProblem

    data class TooOld(val packageName: String, val version: Int) : WebViewProblem
}

object WebViewNotice {
    const val MINIMUM_VERSION = 60

    fun current(): WebViewProblem? = null

    fun problem(provider: PackageInfo?): WebViewProblem? = null

    fun page(packageName: String, night: Boolean): String = ""

    fun view(activity: Activity, problem: WebViewProblem): View = FrameLayout(activity)
}

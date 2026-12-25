package app.devicecloud.backup.bridge

import android.content.Intent
import org.junit.Assert.assertEquals
import org.junit.Test
import org.junit.runner.RunWith
import org.robolectric.RobolectricTestRunner

@RunWith(RobolectricTestRunner::class)
class LaunchPolicyTest {
    private val launcher = Intent(Intent.ACTION_MAIN).addCategory(Intent.CATEGORY_LAUNCHER)

    @Test
    fun theLauncherOnTopOfTheTaskIsADuplicate() =
        assertEquals(true, LaunchPolicy.isDuplicate(isTaskRoot = false, launcher))

    @Test
    fun theRootOfTheTaskAndOtherIntentsLoadTheApp() = assertEquals(
        listOf(false, false, false),
        listOf(
            LaunchPolicy.isDuplicate(isTaskRoot = true, launcher),
            LaunchPolicy.isDuplicate(isTaskRoot = false, Intent()),
            LaunchPolicy.isDuplicate(isTaskRoot = false, Intent(Intent.ACTION_MAIN)),
        ),
    )
}

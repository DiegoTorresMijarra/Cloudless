package app.devicecloud.backup.bridge

import android.Manifest
import android.app.AppOpsManager
import android.app.Application
import androidx.test.core.app.ApplicationProvider
import org.junit.Assert.assertEquals
import org.junit.Test
import org.junit.runner.RunWith
import org.robolectric.RobolectricTestRunner
import org.robolectric.Shadows.shadowOf
import org.robolectric.annotation.Config
import org.robolectric.shadows.ShadowEnvironment

private const val GALLERY = "content://media/external/file"

@RunWith(RobolectricTestRunner::class)
@Config(sdk = [33])
class SourceAccessTest {
    private val application = ApplicationProvider.getApplicationContext<Application>()
    private val access = AndroidSourceAccess(application)

    private fun grant(vararg permissions: String) = shadowOf(application).grantPermissions(*permissions)

    @Test
    fun theGalleryWithoutAnyPermissionLacksTheMediaAndTheLocation() =
        assertEquals(listOf("media", "media_location"), access.missing(GALLERY))

    @Test
    fun theGalleryNamesTheMissingLocation() {
        grant(Manifest.permission.READ_MEDIA_IMAGES, Manifest.permission.READ_MEDIA_VIDEO)

        assertEquals(listOf("media_location"), access.missing(GALLERY))
    }

    @Test
    fun aGrantedGalleryLacksNothing() {
        grant(
            Manifest.permission.READ_MEDIA_IMAGES,
            Manifest.permission.READ_MEDIA_VIDEO,
            Manifest.permission.ACCESS_MEDIA_LOCATION,
        )

        assertEquals(emptyList<String>(), access.missing(GALLERY))
    }

    @Test
    fun aFolderWithoutItsPersistedPermissionLacksIt() = assertEquals(
        listOf("folder_access"),
        access.missing("content://com.android.externalstorage.documents/tree/primary%3ADocs"),
    )

    @Test
    fun aPathWithoutAllFilesAccessLacksIt() {
        // The framework asks about the first external directory of the user.
        ShadowEnvironment.addExternalDir("primary")
        shadowOf(application.getSystemService(AppOpsManager::class.java)).setMode(
            "android:manage_external_storage",
            application.applicationInfo.uid,
            application.packageName,
            AppOpsManager.MODE_ERRORED,
        )

        assertEquals(listOf("all_files"), access.missing("/storage/emulated/0/Docs"))
    }
}

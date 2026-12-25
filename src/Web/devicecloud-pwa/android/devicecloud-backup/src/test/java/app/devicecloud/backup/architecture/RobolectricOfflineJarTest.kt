package app.devicecloud.backup.architecture

import java.io.File
import org.junit.Assert.assertEquals
import org.junit.Test
import org.robolectric.internal.dependency.DependencyJar
import org.robolectric.internal.dependency.DependencyResolver
import org.robolectric.plugins.DefaultSdkProvider

/** The tests run offline, with the jar that Gradle resolved: it has to be the one Robolectric asks for. */
class RobolectricOfflineJarTest {
    @Test
    fun theResolvedAndroidJarIsTheOneThatRobolectricAsksFor() {
        val asked = mutableListOf<DependencyJar>()
        // Robolectric checks that the resolved file exists; any file does.
        val anyJar = File.createTempFile("android-all", ".jar").apply { deleteOnExit() }
        val provider = DefaultSdkProvider(
            DependencyResolver { jar ->
                asked += jar
                anyJar.toURI().toURL()
            },
        )
        // The level of src/test/resources/robolectric.properties.
        provider.sdks.single { it.apiLevel == 36 }.jarPath
        val wanted = asked.single().version

        assertEquals(
            "Set robolectricAndroidAll = \"$wanted\" in gradle/libs.versions.toml",
            wanted,
            System.getProperty("devicecloud.robolectric.android-all"),
        )
    }
}

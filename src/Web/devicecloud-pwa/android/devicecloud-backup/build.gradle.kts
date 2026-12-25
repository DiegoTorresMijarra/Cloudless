import org.jetbrains.kotlin.gradle.dsl.JvmTarget

plugins {
    alias(libs.plugins.android.library)
    alias(libs.plugins.kotlin.android)
}

android {
    namespace = "app.devicecloud.backup"
    compileSdk = rootProject.extra["compileSdkVersion"] as Int

    defaultConfig {
        minSdk = rootProject.extra["minSdkVersion"] as Int
        testInstrumentationRunner = "androidx.test.runner.AndroidJUnitRunner"
    }

    compileOptions {
        sourceCompatibility = JavaVersion.VERSION_21
        targetCompatibility = JavaVersion.VERSION_21
    }

    // Simulated devices shared by the JVM and the instrumented tests.
    sourceSets {
        getByName("test").java.srcDir("src/sharedTest/java")
        getByName("androidTest").java.srcDir("src/sharedTest/java")
        getByName("androidTest").java.srcDir("../androidTestShared/java")
    }

    testOptions {
        unitTests.isIncludeAndroidResources = true
        // The test APK would otherwise target the minimum API, and MediaProvider would treat it unlike the app.
        targetSdk = rootProject.extra["targetSdkVersion"] as Int
    }
}

kotlin {
    compilerOptions { jvmTarget = JvmTarget.JVM_21 }
}

// Robolectric would download its Android jars while the tests run (and Maven Central answers 429 in CI):
// Gradle resolves and caches them like any other artifact, and the tests run offline. One configuration
// per API level: they are versions of one module, and a single one would keep only the highest.
val robolectricAndroidAll = mapOf(
    29 to libs.robolectric.android.all.sdk29,
    32 to libs.robolectric.android.all.sdk32,
    33 to libs.robolectric.android.all.sdk33,
    36 to libs.robolectric.android.all.sdk36,
)
val robolectricConfigurations = robolectricAndroidAll.keys.associateWith { level ->
    configurations.create("robolectricAndroidAllSdk$level") {
        isTransitive = false
        isCanBeConsumed = false
    }
}
val robolectricJars = tasks.register<Sync>("robolectricJars") {
    from(robolectricConfigurations.values)
    into(layout.buildDirectory.dir("robolectric"))
}

tasks.withType<Test>().configureEach {
    inputs.files(robolectricJars)
    // The fake documents provider keeps its files on disk: without a UTF-8 locale the JVM mangles
    // the names that are not ASCII.
    environment("LC_ALL", "C.UTF-8")
    systemProperty("robolectric.offline", "true")
    systemProperty("robolectric.dependency.dir", layout.buildDirectory.dir("robolectric").get().asFile.path)
    systemProperty(
        "devicecloud.robolectric.android-all",
        robolectricAndroidAll.entries.joinToString(",") { (level, jar) -> "$level=${jar.get().versionConstraint.requiredVersion}" },
    )
}

// Needs the `npm ci` of the PWA, which the build of the app needs anyway.
val checkWebViewMinimum = tasks.register<Exec>("checkWebViewMinimum") {
    commandLine("node", rootProject.file("check-webview-minimum.mjs").path)
}
tasks.named("check") { dependsOn(checkWebViewMinimum) }

dependencies {
    robolectricAndroidAll.forEach { (level, jar) -> add(robolectricConfigurations.getValue(level).name, jar) }

    api(project(":engine"))
    api(project(":capacitor-android"))
    implementation(libs.androidx.work.runtime)
    implementation(libs.androidx.webkit)

    testImplementation(testFixtures(project(":engine")))
    testImplementation(libs.junit)
    testImplementation(libs.robolectric)
    testImplementation(libs.androidx.test.core)
    testImplementation(libs.androidx.work.testing)
    testImplementation(libs.androidx.test.ext.junit)
    testImplementation(libs.mockwebserver)

    androidTestImplementation(testFixtures(project(":engine")))
    androidTestImplementation(libs.junit)
    androidTestImplementation(libs.androidx.test.core)
    androidTestImplementation(libs.androidx.test.runner)
    androidTestImplementation(libs.androidx.test.ext.junit)
    androidTestImplementation(libs.androidx.test.uiautomator)
    androidTestImplementation(libs.mockwebserver)
}

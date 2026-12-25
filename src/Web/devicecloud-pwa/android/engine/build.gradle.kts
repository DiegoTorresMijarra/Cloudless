import org.jetbrains.kotlin.gradle.dsl.JvmTarget

// Pure JVM: no Android SDK on the classpath, so `android.*` does not compile here (app-android.md §2.2).
plugins {
    alias(libs.plugins.kotlin.jvm)
    `java-library`
    `java-test-fixtures`
}

java {
    sourceCompatibility = JavaVersion.VERSION_21
    targetCompatibility = JavaVersion.VERSION_21
}

kotlin {
    compilerOptions { jvmTarget = JvmTarget.JVM_21 }
}

dependencies {
    api(libs.coroutines.core)
    implementation(libs.okhttp)
    // Android ships its own org.json: the artifact must not reach the APK.
    compileOnly(libs.json)

    // Contract suites of the platform ports are published here for the plugin to inherit.
    testFixturesApi(libs.junit)
    testFixturesCompileOnly(libs.json)

    testImplementation(libs.junit)
    testImplementation(libs.json)
    testImplementation(libs.mockwebserver)
}

// Samples shared with the .NET side (protocol-v1/README.md): an input of the tests, so a regenerated one is never served from cache.
tasks.test {
    val samples = rootProject.file("../../../../tests/Fixtures/protocol-v1")
    inputs.dir(samples).withPropertyName("protocolSamples").withPathSensitivity(PathSensitivity.RELATIVE)
    systemProperty("devicecloud.protocolSamples", samples.absolutePath)

    // Filter cases shared with the PC agent (agente-pc.md 4.3).
    val filterCases = rootProject.file("../../../../tests/Fixtures/job-filters/cases.json")
    inputs.file(filterCases).withPropertyName("jobFilterCases").withPathSensitivity(PathSensitivity.RELATIVE)
    systemProperty("devicecloud.jobFilterCases", filterCases.absolutePath)
}

// Against a real server (server-contract.sh starts it with Docker): not part of `check`, which must run without Docker.
tasks.register<Test>("serverContractTest") {
    description = "Contract of the engine with a real server."
    group = "verification"
    testClassesDirs = sourceSets.test.get().output.classesDirs
    classpath = sourceSets.test.get().runtimeClasspath
    filter { includeTestsMatching("app.devicecloud.engine.contract.*") }
    outputs.upToDateWhen { false }
}

tasks.test { filter { excludeTestsMatching("app.devicecloud.engine.contract.*") } }

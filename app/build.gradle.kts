import java.io.File
import java.util.Properties
import org.gradle.api.DefaultTask
import org.gradle.api.provider.Property
import org.gradle.api.tasks.Input
import org.gradle.api.tasks.TaskAction

abstract class VerifyReleaseConfiguration : DefaultTask() {
    @get:Input
    abstract val keystorePath: Property<String>

    @get:Input
    abstract val credentialsComplete: Property<Boolean>

    @get:Input
    abstract val productionDomain: Property<Boolean>

    @get:Input
    abstract val releaseAuditRequired: Property<Boolean>

    @get:Input
    abstract val releaseAuditPath: Property<String>

    @TaskAction
    fun verify() {
        require(File(keystorePath.get()).isFile) {
            "Release signing keystore is required."
        }
        require(credentialsComplete.get()) {
            "Complete release signing credentials are required."
        }
        require(productionDomain.get()) {
            "Release builds must use the production TARVIS domain."
        }
        require(
            !releaseAuditRequired.get() ||
                File(releaseAuditPath.get()).let { it.isFile && it.canExecute() }
        ) {
            "The local release audit is required but unavailable."
        }
    }
}

plugins {
    id("com.android.application")
    id("org.jetbrains.kotlin.plugin.compose")
}

val appVersionName = "24"
val appVersionCode = 24
val releaseApkBaseName = "TARVIS"

val localProperties = Properties()
val localPropertiesFile = rootProject.file("local.properties")
if (localPropertiesFile.exists()) {
    localProperties.load(localPropertiesFile.inputStream())
}

fun buildConfigString(value: String): String =
    "\"" + value.replace("\\", "\\\\").replace("\"", "\\\"") + "\""

val wdttPlusDomain = localProperties.getProperty("WDTT_PLUS_DOMAIN")
    ?.trim()
    ?.trimEnd('/')
    ?.takeIf { it.isNotBlank() }
    ?: "wdttplus.ru"
val remoteActionPreview = providers.gradleProperty("REMOTE_ACTION_PREVIEW")
    .orNull
    ?.toBooleanStrictOrNull()
    ?: false
val releaseKeystoreProperty = localProperties.getProperty("KEYSTORE_FILE")
    ?.trim()
    .orEmpty()
val releaseKeystoreFile = when {
    releaseKeystoreProperty.startsWith("..") ->
        rootDir.resolve(releaseKeystoreProperty.removePrefix("../"))
    releaseKeystoreProperty.isNotBlank() -> file(releaseKeystoreProperty)
    else -> null
}
val releaseCredentialsComplete =
    listOf("KEYSTORE_PASSWORD", "KEY_ALIAS", "KEY_PASSWORD")
        .all { !localProperties.getProperty(it).isNullOrBlank() }
val localReleaseAuditRequired = rootProject.file("release.keystore").exists()
val localReleaseAudit = rootProject.file("release-audit")
val localClientModeProperties = Properties()
val localClientModeFile = rootProject.file(".codex-local/android-build/client-mode.properties")
if (localClientModeFile.isFile) {
    localClientModeProperties.load(localClientModeFile.inputStream())
}
val localReleaseLike = localClientModeProperties.getProperty("release_like")
    ?.trim()
    ?.toBooleanStrictOrNull()
    ?: false
val localDiagnostics = localClientModeProperties.getProperty("diagnostics")
    ?.trim()?.toBooleanStrictOrNull() ?: false
// High-volume per-path measurements are opt-in even in local diagnostic builds.
val transportDiagnostics = localDiagnostics && providers.gradleProperty("TRANSPORT_METRICS")
    .map { it.toBooleanStrict() }.getOrElse(false)

android {
    namespace = "com.wdtt.plus"
    compileSdk = 36

    defaultConfig {
        applicationId = "com.wdtt.plus"
        minSdk = 28
        targetSdk = 35
        versionCode = 24
        versionName = appVersionName
        buildConfigField("String", "MOD_RELEASE_DATE", "\"25.12.2026\"")
        buildConfigField("boolean", "TRANSPORT_DIAGNOSTICS", transportDiagnostics.toString())
        buildConfigField("String", "WDTT_PLUS_DOMAIN", buildConfigString(wdttPlusDomain))
        manifestPlaceholders["wdttPlusDomain"] = wdttPlusDomain
        manifestPlaceholders["appLabel"] = "TARVIS"

        testInstrumentationRunner = "androidx.test.runner.AndroidJUnitRunner"
        vectorDrawables {
            useSupportLibrary = true
        }

        ndk {
            abiFilters.addAll(listOf("arm64-v8a", "armeabi-v7a", "x86_64"))
        }
    }

    splits {
        abi {
            isEnable = true
            reset()
            include("arm64-v8a", "armeabi-v7a", "x86_64")
            isUniversalApk = true
        }
    }

    signingConfigs {
        create("release") {
            if (releaseKeystoreFile?.isFile == true) {
                storeFile = releaseKeystoreFile
                storePassword = localProperties.getProperty("KEYSTORE_PASSWORD")
                keyAlias = localProperties.getProperty("KEY_ALIAS")
                keyPassword = localProperties.getProperty("KEY_PASSWORD")
            }
            enableV1Signing = true
            enableV2Signing = true
            enableV3Signing = true
        }
    }

    buildTypes {
        getByName("debug") {
            applicationIdSuffix = ".preview"
            versionNameSuffix = "-preview"
            manifestPlaceholders["appLabel"] = "TARVIS Preview"
            buildConfigField("boolean", "REMOTE_ACTION_PREVIEW", remoteActionPreview.toString())
        }
        getByName("release") {
            buildConfigField("boolean", "REMOTE_ACTION_PREVIEW", "false")
            isMinifyEnabled = true
            isShrinkResources = true
            proguardFiles(
                getDefaultProguardFile("proguard-android-optimize.txt"),
                "proguard-rules.pro"
            )
            if (releaseKeystoreFile?.isFile == true) {
                signingConfig = signingConfigs.getByName("release")
            }
        }
        create("preview") {
            initWith(getByName("release"))
            if (!localReleaseLike) {
                versionNameSuffix = "-preview-ui2"
            }
            manifestPlaceholders["appLabel"] =
                if (localReleaseLike) "TARVIS" else "TARVIS Preview"
            buildConfigField("boolean", "REMOTE_ACTION_PREVIEW", (!localReleaseLike).toString())
            signingConfig = signingConfigs.getByName("release")
        }
    }

    packaging {
        jniLibs {
            useLegacyPackaging = true
        }
        resources {
            excludes += "/META-INF/{AL2.0,LGPL2.1}"
            excludes += "/META-INF/INDEX.LIST"
            excludes += "/META-INF/DEPENDENCIES"
        }
    }

    buildFeatures {
        compose = true
        buildConfig = true
    }

    lint {
        checkReleaseBuilds = true
        abortOnError = true
    }

    compileOptions {
        sourceCompatibility = JavaVersion.VERSION_17
        targetCompatibility = JavaVersion.VERSION_17
    }

    sourceSets {
        getByName("main") {
            jniLibs.setSrcDirs(listOf("src/main/jniLibs"))
        }
        val privateAdapterTests = rootProject.file(".codex-local/android-vk-release-tests")
        if (privateAdapterTests.isDirectory) {
            getByName("test") { kotlin.directories.add(privateAdapterTests.absolutePath) }
        }
    }
}

val verifyReleaseConfiguration =
    tasks.register<VerifyReleaseConfiguration>("verifyReleaseConfiguration") {
        keystorePath.set(releaseKeystoreFile?.absolutePath.orEmpty())
        credentialsComplete.set(releaseCredentialsComplete)
        productionDomain.set(wdttPlusDomain == "wdttplus.ru")
        releaseAuditRequired.set(localReleaseAuditRequired)
        releaseAuditPath.set(localReleaseAudit.absolutePath)
    }

tasks.matching { it.name == "preReleaseBuild" }.configureEach {
    dependsOn(verifyReleaseConfiguration)
}

val goClientDir = rootProject.layout.projectDirectory.dir("go_client")
val jniLibsDir = layout.projectDirectory.dir("src/main/jniLibs")
val serverAssetFile = layout.projectDirectory.file("src/main/assets/server")
val operationAssetFile = layout.projectDirectory.file("src/main/assets/server-operation")
val androidSdkDir = localProperties.getProperty("sdk.dir")
    ?: System.getenv("ANDROID_HOME")
    ?: System.getenv("ANDROID_SDK_ROOT")

tasks.register<Exec>("buildNativeClient") {
    group = "build"
    description = "Builds Android libclient.so binaries from go_client sources."

    inputs.files(fileTree(goClientDir.asFile) {
        include("**/*.go", "go.mod", "go.sum")
    })
    inputs.files(fileTree(rootProject.file("pathprobe")) { include("**/*.go", "go.mod") })
    outputs.files(
        listOf("arm64-v8a", "armeabi-v7a", "x86_64").map { abi ->
            jniLibsDir.file("$abi/libclient.so")
        }
    )

    commandLine(
        "bash",
        "-lc",
        """
            set -euo pipefail
            sdk_dir="${'$'}1"
            go_dir="${'$'}2"
            jni_dir="${'$'}3"
            if [ -z "${'$'}sdk_dir" ]; then
                echo "Android SDK not found. Set sdk.dir in local.properties or ANDROID_HOME." >&2
                exit 1
            fi
            ndk_bin="$(ls -d "${'$'}sdk_dir"/ndk/*/toolchains/llvm/prebuilt/linux-x86_64/bin 2>/dev/null | sort -V | tail -n 1)"
            if [ -z "${'$'}ndk_bin" ]; then
                echo "Android NDK not found under ${'$'}sdk_dir/ndk." >&2
                exit 1
            fi
            build_one() {
                abi="${'$'}1"
                goarch="${'$'}2"
                cc="${'$'}3"
                goarm="${'$'}4"
                mkdir -p "${'$'}jni_dir/${'$'}abi"
                if [ -n "${'$'}goarm" ]; then
                    env GOOS=android GOARCH="${'$'}goarch" GOARM="${'$'}goarm" CGO_ENABLED=1 CC="${'$'}ndk_bin/${'$'}cc" \
                        go build -buildvcs=false -trimpath \
                        -ldflags="-s -w -checklinkname=0 -linkmode=external -extldflags=-Wl,-z,max-page-size=16384" \
                        -buildmode=pie \
                        -o "${'$'}jni_dir/${'$'}abi/libclient.so" .
                else
                    env GOOS=android GOARCH="${'$'}goarch" CGO_ENABLED=1 CC="${'$'}ndk_bin/${'$'}cc" \
                        go build -buildvcs=false -trimpath \
                        -ldflags="-s -w -checklinkname=0 -linkmode=external -extldflags=-Wl,-z,max-page-size=16384" \
                        -buildmode=pie \
                        -o "${'$'}jni_dir/${'$'}abi/libclient.so" .
                fi
            }
            cd "${'$'}go_dir"
            build_one arm64-v8a arm64 aarch64-linux-android29-clang ""
            build_one armeabi-v7a arm armv7a-linux-androideabi29-clang 7
            build_one x86_64 amd64 x86_64-linux-android29-clang ""
        """.trimIndent(),
        "bash",
        androidSdkDir.orEmpty(),
        goClientDir.asFile.absolutePath,
        jniLibsDir.asFile.absolutePath
    )
}

val verify16KbNativeLibraries = tasks.register<Exec>("verify16KbNativeLibraries") {
    group = "verification"
    description = "Verifies 16 KiB LOAD alignment for every 64-bit Android native library."
    dependsOn("mergeReleaseNativeLibs")

    val mergedNativeLibs = layout.buildDirectory.dir(
        "intermediates/merged_native_libs/release/mergeReleaseNativeLibs/out/lib"
    )
    inputs.dir(mergedNativeLibs)

    commandLine(
        "bash",
        "-lc",
        """
            set -euo pipefail
            lib_root="${'$'}1"
            sdk_dir="${'$'}2"
            readelf_bin="$(command -v readelf || true)"
            if [ -z "${'$'}readelf_bin" ] && [ -n "${'$'}sdk_dir" ]; then
                readelf_bin="$(ls -d "${'$'}sdk_dir"/ndk/*/toolchains/llvm/prebuilt/linux-x86_64/bin/llvm-readelf 2>/dev/null | sort -V | tail -n 1)"
            fi
            if [ -z "${'$'}readelf_bin" ] || [ ! -x "${'$'}readelf_bin" ]; then
                echo "readelf is required to verify Android native page alignment." >&2
                exit 1
            fi
            found=0
            for abi in arm64-v8a x86_64; do
                abi_dir="${'$'}lib_root/${'$'}abi"
                [ -d "${'$'}abi_dir" ] || continue
                while IFS= read -r -d '' library; do
                    found=1
                    while IFS= read -r alignment; do
                        value=${'$'}((alignment))
                        if [ "${'$'}value" -lt 16384 ]; then
                            echo "Native library is not compatible with 16 KiB pages: ${'$'}library (LOAD align=${'$'}alignment)" >&2
                            exit 1
                        fi
                    done < <("${'$'}readelf_bin" -lW "${'$'}library" | awk '${'$'}1 == "LOAD" { print ${'$'}NF }')
                done < <(find "${'$'}abi_dir" -type f -name '*.so' -print0)
            done
            if [ "${'$'}found" -ne 1 ]; then
                echo "No 64-bit Android native libraries found under ${'$'}lib_root." >&2
                exit 1
            fi
            echo "All 64-bit Android native libraries use 16 KiB-compatible LOAD alignment."
        """.trimIndent(),
        "bash",
        mergedNativeLibs.get().asFile.absolutePath,
        androidSdkDir.orEmpty(),
    )
}

tasks.matching { it.name == "packageRelease" }.configureEach {
    dependsOn(verify16KbNativeLibraries)
}

tasks.matching {
    it.name.startsWith("merge") &&
        (it.name.endsWith("NativeLibs") || it.name.endsWith("JniLibFolders"))
}.configureEach {
    dependsOn("buildNativeClient")
}

val verifyVersionSynchronization = tasks.register<Exec>("verifyVersionSynchronization") {
    group = "verification"
    description = "Fails when Android, wdtt-server, installers, or the release changelog use different versions."
    workingDir(rootProject.layout.projectDirectory.asFile)
    commandLine("bash", rootProject.file("server-installer/tests/version_sync_test.sh").absolutePath)
}

tasks.register<Exec>("buildServerAsset") {
    group = "build"
    description = "Builds the Linux wdtt-server binary embedded into Android deploy assets."
    dependsOn(verifyVersionSynchronization)
    workingDir(rootProject.layout.projectDirectory.asFile)

    inputs.files(fileTree(rootProject.layout.projectDirectory.asFile) {
        include("*.go", "go.mod", "go.sum")
        exclude("build/**", "app/**", "go_client/**")
    })
    inputs.files(fileTree(rootProject.file("pathprobe")) { include("**/*.go", "go.mod") })
    outputs.file(serverAssetFile)

    commandLine(
        "bash",
        "-lc",
        """
            set -euo pipefail
            out="${'$'}1"
            mkdir -p "$(dirname "${'$'}out")"
            env GOOS=linux GOARCH=amd64 CGO_ENABLED=0 \
                go build -buildvcs=false -trimpath -ldflags="-s -w" -o "${'$'}out" .
        """.trimIndent(),
        "bash",
        serverAssetFile.asFile.absolutePath
    )
}

tasks.register<Exec>("buildServerOperationAsset") {
    group = "build"
    description = "Builds the dependency-free Linux server operation helper."
    workingDir(rootProject.layout.projectDirectory.asFile)
    inputs.files(fileTree(rootProject.file("server-update")) { include("*.go") })
    inputs.files(rootProject.files("go.mod", "go.sum"))
    outputs.file(operationAssetFile)
    commandLine("env", "GOOS=linux", "GOARCH=amd64", "CGO_ENABLED=0", "go", "build",
        "-buildvcs=false", "-trimpath", "-ldflags=-s -w", "-o", operationAssetFile.asFile.absolutePath, "./server-update")
}

tasks.matching {
    it.name.startsWith("merge") && it.name.endsWith("Assets")
}.configureEach {
    dependsOn("buildServerAsset", "buildServerOperationAsset")
}

// Native artifacts remain ordered only, so ordinary source-only lint does not
// build them. The standalone installer is intentionally never an Android asset.
tasks.matching { it.name.contains("Lint", ignoreCase = true) }.configureEach {
    mustRunAfter("buildServerAsset", "buildServerOperationAsset", "buildNativeClient")
}

val nameReleaseApks = tasks.register<Exec>("nameReleaseApks") {
    group = "build"
    description = "Copies release APKs to filenames with app name and version."
    dependsOn("packageRelease")

    val releaseDir = layout.buildDirectory.dir("outputs/apk/release")
    val namedReleaseDir = layout.buildDirectory.dir("outputs/apk/release/named")
    val variants = listOf("universal", "arm64-v8a", "armeabi-v7a", "x86_64")

    inputs.files(variants.map { abi -> releaseDir.map { it.file("app-$abi-release.apk") } })
    outputs.files(variants.map { abi -> namedReleaseDir.map { it.file("$releaseApkBaseName-v$appVersionName-$abi-release.apk") } })

    commandLine(
        "bash",
        "-lc",
        """
            set -euo pipefail
            release_dir="${'$'}1"
            named_dir="${'$'}2"
            app_name="${'$'}3"
            version="${'$'}4"
            cursor="${'$'}named_dir"
            while [ "${'$'}cursor" != / ]; do
                [ ! -L "${'$'}cursor" ] || exit 2
                cursor="$(dirname "${'$'}cursor")"
            done
            mkdir -p "${'$'}named_dir"
            for abi in universal arm64-v8a armeabi-v7a x86_64; do
                cp "${'$'}release_dir/app-${'$'}abi-release.apk" "${'$'}named_dir/${'$'}app_name-v${'$'}version-${'$'}abi-release.apk"
            done
            # Удаляем только старые стандартные имена после копирования всего
            # нового набора. Прочие файлы, ссылки и готовый релиз не затрагиваются.
            for abi in universal arm64-v8a armeabi-v7a x86_64; do
                current="${'$'}app_name-v${'$'}version-${'$'}abi-release.apk"
                for old in "${'$'}named_dir/${'$'}app_name"-v*-"${'$'}abi"-release.apk; do
                    [ -f "${'$'}old" ] && [ ! -L "${'$'}old" ] || continue
                    name="${'$'}{old##*/}"
                    number="${'$'}{name#"${'$'}app_name-v"}"
                    number="${'$'}{number%"-${'$'}abi-release.apk"}"
                    [[ "${'$'}number" =~ ^[0-9]+${'$'} ]] || continue
                    [ "${'$'}name" = "${'$'}current" ] || rm -- "${'$'}old"
                done
            done
        """.trimIndent(),
        "bash",
        releaseDir.get().asFile.absolutePath,
        namedReleaseDir.get().asFile.absolutePath,
        releaseApkBaseName,
        appVersionName
    )
}

val serverInstallerReleaseScript = rootProject.file("server-installer/release_bundle.sh")

val invalidateGithubReleaseArtifacts = tasks.register<Exec>("invalidateGithubReleaseArtifacts") {
    group = "distribution"
    description = "Removes any previous GitHub-ready set before a new release build starts."
    workingDir(rootProject.layout.projectDirectory.asFile)
    commandLine(serverInstallerReleaseScript.absolutePath, "invalidate")
}

val prepareGithubReleaseArtifacts = tasks.register<Exec>("prepareGithubReleaseArtifacts") {
    group = "distribution"
    description = "After a successful audited release build, creates one verified GitHub upload set."
    dependsOn(invalidateGithubReleaseArtifacts, "assembleRelease", "auditReleaseApks")
    workingDir(rootProject.layout.projectDirectory.asFile)
    commandLine(serverInstallerReleaseScript.absolutePath, "prepare")
    mustRunAfter("auditReleaseApks")
}

val verifyGithubReleaseArtifacts = tasks.register<Exec>("verifyGithubReleaseArtifacts") {
    group = "verification"
    description = "Read-only verification of every APK and the standalone server archive."
    workingDir(rootProject.layout.projectDirectory.asFile)
    commandLine(serverInstallerReleaseScript.absolutePath, "verify")
    mustRunAfter(prepareGithubReleaseArtifacts)
}

val auditReleaseApks = tasks.register<Exec>("auditReleaseApks") {
    group = "verification"
    description = "Runs the configured local source and APK publication audit."
    dependsOn(nameReleaseApks)
    enabled = localReleaseAuditRequired

    val namedReleaseDir = layout.buildDirectory.dir("outputs/apk/release/named").get().asFile
    val variants = listOf("universal", "arm64-v8a", "armeabi-v7a", "x86_64")
    val releaseApks = variants.map { abi ->
        namedReleaseDir.resolve("$releaseApkBaseName-v$appVersionName-$abi-release.apk")
    }
    inputs.files(releaseApks)
    commandLine(
        listOf(
            localReleaseAudit.absolutePath,
            rootDir.absolutePath,
        ) + releaseApks.map(File::getAbsolutePath)
    )
}

tasks.matching { it.name == "assembleRelease" }.configureEach {
    mustRunAfter(invalidateGithubReleaseArtifacts)
    finalizedBy(auditReleaseApks)
}

nameReleaseApks.configure {
    mustRunAfter(invalidateGithubReleaseArtifacts)
}

// During GitHub bundle preparation the invalidation task is part of the graph.
// Make it the first task unconditionally: Gradle may otherwise schedule shared
// pre-build tasks before tasks whose names explicitly contain "Release".
tasks.configureEach {
    if (name != "invalidateGithubReleaseArtifacts") {
        mustRunAfter(invalidateGithubReleaseArtifacts)
    }
}

dependencies {
    implementation("com.squareup.okhttp3:okhttp:4.12.0")
    implementation("androidx.webkit:webkit:1.13.0")
    testImplementation("com.squareup.okhttp3:mockwebserver:4.12.0")
    implementation("androidx.core:core-ktx:1.15.0")
    implementation(platform("androidx.compose:compose-bom:2024.12.01"))
    implementation("androidx.compose.ui:ui")
    implementation("androidx.compose.ui:ui-graphics")
    implementation("androidx.compose.ui:ui-tooling-preview")
    debugImplementation("androidx.compose.ui:ui-tooling")
    implementation("androidx.compose.foundation:foundation")
    implementation("androidx.compose.material3:material3")
    implementation("androidx.compose.material:material-icons-extended")
    implementation("androidx.activity:activity-compose:1.9.3")
    implementation("androidx.browser:browser:1.9.0")
    implementation("androidx.lifecycle:lifecycle-runtime-ktx:2.8.7")
    implementation("androidx.lifecycle:lifecycle-runtime-compose:2.8.7")
    implementation("androidx.lifecycle:lifecycle-viewmodel-compose:2.8.7")
    implementation("androidx.datastore:datastore-preferences:1.1.1")
    implementation("com.wireguard.android:tunnel:1.0.20260102")
    implementation("com.github.mwiede:jsch:2.28.7")
    implementation("org.bouncycastle:bcprov-jdk18on:1.85.2")
    implementation("com.journeyapps:zxing-android-embedded:4.3.0")
    implementation("com.google.zxing:core:3.5.4")
    testImplementation("junit:junit:4.13.2")
    testImplementation("org.json:json:20260522")
}

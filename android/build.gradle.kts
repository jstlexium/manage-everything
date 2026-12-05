// App Android (jeux seulement, comme l'iPhone) : compilée par .github/workflows/android.yml.
// L'interface est celle de l'iPhone : ios/App/web, servie depuis les assets.
import org.jetbrains.kotlin.gradle.dsl.JvmTarget

plugins {
    id("com.android.application") version "8.7.3"
    id("org.jetbrains.kotlin.android") version "2.1.0"
}

android {
    namespace = "com.jstlexium.manageeverything"
    compileSdk = 35
    defaultConfig {
        applicationId = "com.jstlexium.manageeverything.games"
        minSdk = 26
        targetSdk = 34 // pas d'affichage bord à bord forcé (35) : la page n'a pas à gérer les barres système
        versionCode = System.getenv("GITHUB_RUN_NUMBER")?.toInt() ?: 1 // doit croître pour installer par-dessus
        versionName = System.getenv("APP_VERSION") ?: "dev"
    }
    sourceSets["main"].assets.srcDir("../ios/App/web")
    signingConfigs {
        create("release") {
            // Clé de signature dans les secrets GitHub : la même pour toujours, sinon pas de mise à jour par-dessus.
            storeFile = file("release.p12")
            storeType = "pkcs12"
            storePassword = System.getenv("KEYSTORE_PASSWORD")
            keyAlias = "manage"
            keyPassword = System.getenv("KEYSTORE_PASSWORD")
        }
    }
    buildTypes {
        release {
            isMinifyEnabled = false
            signingConfig = signingConfigs.getByName("release")
        }
    }
    compileOptions {
        sourceCompatibility = JavaVersion.VERSION_17
        targetCompatibility = JavaVersion.VERSION_17
    }
}

kotlin {
    compilerOptions { jvmTarget = JvmTarget.JVM_17 }
}

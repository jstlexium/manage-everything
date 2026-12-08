package com.jstlexium.manageeverything.games

import android.app.Activity
import android.app.Dialog
import android.app.PendingIntent
import android.content.Intent
import android.content.pm.PackageInstaller
import android.graphics.Color
import android.net.Uri
import android.os.Build
import android.os.Handler
import android.os.Looper
import android.provider.Settings
import android.security.keystore.KeyGenParameterSpec
import android.security.keystore.KeyProperties
import android.util.Base64
import android.webkit.CookieManager
import android.webkit.RenderProcessGoneDetail
import android.webkit.WebResourceRequest
import android.webkit.WebView
import android.webkit.WebViewClient
import app.tauri.annotation.Command
import app.tauri.annotation.TauriPlugin
import app.tauri.plugin.Invoke
import app.tauri.plugin.JSObject
import app.tauri.plugin.Plugin
import org.json.JSONObject
import org.json.JSONTokener
import java.net.HttpURLConnection
import java.net.URL
import java.net.URLDecoder
import java.security.KeyStore
import java.util.concurrent.Executors
import javax.crypto.Cipher
import javax.crypto.KeyGenerator
import javax.crypto.SecretKey
import javax.crypto.spec.GCMParameterSpec

private const val INSTALL_STATUS = "com.jstlexium.manageeverything.INSTALL_STATUS"

/**
 * Plugin « native » de l'app Rust (rust/src/mobile.rs) : ce que le Rust ne peut pas faire seul sur Android.
 * Repris de l'ancienne app (android/…/MainActivity.kt) : connexion Riot / Epic, cookies, secrets, APK, vidéo, alertes, ancien stockage.
 */
@TauriPlugin
class NativePlugin(private val activity: Activity) : Plugin(activity) {
    private val main = Handler(Looper.getMainLooper())
    private val pool = Executors.newCachedThreadPool()

    private fun args(invoke: Invoke) = JSONObject(invoke.getArgs().toString())
    private fun JSONObject.str(key: String): String? = if (isNull(key)) null else optString(key)

    /** Réponse : valeur (texte, booléen, objet JSON, liste) ou erreur = message lu par le JS. */
    private fun reply(invoke: Invoke, value: Any?, error: String?) {
        if (error != null) return invoke.reject(error)
        // Enveloppe {v: valeur} : le Rust la déballe (null compris).
        invoke.resolve(JSObject().apply { put("v", if (value is List<*>) org.json.JSONArray(value) else value ?: JSONObject.NULL) })
    }

    private fun bg(invoke: Invoke, block: () -> Unit) = pool.execute {
        try { block() } catch (e: Throwable) { reply(invoke, null, e.message ?: e.javaClass.simpleName) }
    }

    @Command fun open(invoke: Invoke) {
        val url = args(invoke).optString("url")
        main.post {
            if (url.startsWith("https://") || url.startsWith("http://")) try { activity.startActivity(Intent(Intent.ACTION_VIEW, Uri.parse(url))) } catch (_: Exception) { }
            reply(invoke, true, null)
        }
    }

    // Jeux mobiles installés (ids des onglets) ; paquets déclarés dans <queries> du manifeste.
    @Command fun installedGames(invoke: Invoke) = reply(invoke, listOf(
        "fortnite" to "com.epicgames.fortnite",
        "wuwa" to "com.kurogame.wutheringwaves.global",
        "zzz" to "com.HoYoverse.Nap",
    ).filter { (_, pkg) -> try { activity.packageManager.getPackageInfo(pkg, 0); true } catch (_: Exception) { false } }.map { it.first }, null)

    @Command fun secretGet(invoke: Invoke) = bg(invoke) { reply(invoke, secretGet(args(invoke).optString("key")), null) }
    @Command fun secretSet(invoke: Invoke) = bg(invoke) {
        val m = args(invoke)
        secretSet(m.optString("key"), m.str("value"))
        reply(invoke, true, null)
    }

    @Command fun installApk(invoke: Invoke) = bg(invoke) { installApk(args(invoke).optString("url"), invoke) }

    @Command fun video(invoke: Invoke) {
        val html = args(invoke).optString("html")
        main.post { showVideo(html); reply(invoke, true, null) }
    }

    // Favoris à surveiller en boutique (ShopJob) ; demande l'autorisation des notifications s'il y en a.
    @Command fun watchShop(invoke: Invoke) = bg(invoke) {
        val m = args(invoke)
        (if (m.optString("game") == "fortnite") ShopJob.fortniteFile(activity) else ShopJob.watchFile(activity)).apply { parentFile?.mkdirs() }
            .writeText(m.optString("data"))
        ShopJob.schedule(activity)
        val hasFavs = (JSONObject(m.optString("data")).optJSONObject("favorites")?.length() ?: 0) > 0
        if (hasFavs && Build.VERSION.SDK_INT >= 33
            && activity.checkSelfPermission("android.permission.POST_NOTIFICATIONS") != android.content.pm.PackageManager.PERMISSION_GRANTED) {
            main.post { activity.requestPermissions(arrayOf("android.permission.POST_NOTIFICATIONS"), 2) }
        }
        reply(invoke, true, null)
    }

    @Command fun riotAuth(invoke: Invoke) {
        val silent = !args(invoke).optBoolean("interactive")
        main.post { Auth(riot = true, silent = silent, invoke).start() }
    }
    @Command fun epicLogin(invoke: Invoke) { main.post { Auth(riot = false, silent = false, invoke).start() } }
    // shortcut: Android ne sait pas trier les cookies par site : efface tout sauf Riot (remis après) ; à affiner si gênant.
    @Command fun logout(invoke: Invoke) { main.post { setRiotCookies(riotCookies(), invoke) } }
    // Plusieurs comptes Riot : sans « set », les cookies Riot actuels ; avec, les remplace (null = aucun).
    @Command fun riotCookies(invoke: Invoke) {
        val m = args(invoke)
        main.post { if (m.has("set")) setRiotCookies(m.str("set"), invoke) else reply(invoke, riotCookies(), null) }
    }

    /** Stockage de l'ancienne app (page file:///android_asset/index.html) : lu dans une vue invisible de même origine. */
    @Command fun legacyStorage(invoke: Invoke) {
        main.post {
            val view = WebView(activity)
            view.settings.javaScriptEnabled = true
            view.settings.domStorageEnabled = true
            @Suppress("DEPRECATION")
            view.settings.allowFileAccess = true
            view.webViewClient = object : WebViewClient() {
                override fun onPageFinished(v: WebView, url: String?) {
                    v.evaluateJavascript("JSON.stringify(Object.assign({}, localStorage))") { result ->
                        val text = try { JSONTokener(result).nextValue() as? String } catch (_: Exception) { null }
                        reply(invoke, text?.let { JSONObject(it) } ?: JSONObject(), null)
                        main.post { v.destroy() }
                    }
                }
            }
            view.loadUrl("file:///android_asset/legacy.html")
        }
    }

    /** Mise à jour : télécharge l'APK dans une session d'installation ; Android demande ensuite confirmation. Même clé de signature obligatoire. */
    private fun installApk(url: String, invoke: Invoke) {
        val pm = activity.packageManager
        if (!pm.canRequestPackageInstalls()) {
            main.post { activity.startActivity(Intent(Settings.ACTION_MANAGE_UNKNOWN_APP_SOURCES, Uri.parse("package:${activity.packageName}"))) }
            return reply(invoke, null, "permission")
        }
        try {
            val installer = pm.packageInstaller
            val id = installer.createSession(PackageInstaller.SessionParams(PackageInstaller.SessionParams.MODE_FULL_INSTALL))
            installer.openSession(id).use { session ->
                val c = URL(url).openConnection() as HttpURLConnection
                c.inputStream.use { input ->
                    session.openWrite("app.apk", 0, -1).use { out ->
                        input.copyTo(out)
                        session.fsync(out)
                    }
                }
                val flags = PendingIntent.FLAG_UPDATE_CURRENT or (if (Build.VERSION.SDK_INT >= 31) PendingIntent.FLAG_MUTABLE else 0)
                val status = PendingIntent.getActivity(activity, 0, Intent(activity, MainActivity::class.java).setAction(INSTALL_STATUS), flags)
                session.commit(status.intentSender)
            }
            reply(invoke, true, null)
        } catch (e: Exception) {
            reply(invoke, null, e.message ?: "téléchargement impossible")
        }
    }

    override fun onNewIntent(intent: Intent) {
        if (intent.action == INSTALL_STATUS
            && intent.getIntExtra(PackageInstaller.EXTRA_STATUS, -1) == PackageInstaller.STATUS_PENDING_USER_ACTION) {
            @Suppress("DEPRECATION")
            intent.getParcelableExtra<Intent>(Intent.EXTRA_INTENT)?.let { activity.startActivity(it) }
        }
    }

    /** Lecteur YouTube en fenêtre 16:9 ; YouTube refuse un lecteur sans page d'origine https : adresse https locale. */
    private fun showVideo(html: String) {
        val player = WebView(activity)
        player.setBackgroundColor(Color.BLACK)
        player.settings.javaScriptEnabled = true
        player.settings.mediaPlaybackRequiresUserGesture = false
        player.loadDataWithBaseURL("https://app.manage-everything.local/", html, "text/html", "utf-8", null)
        val width = activity.resources.displayMetrics.widthPixels
        Dialog(activity, android.R.style.Theme_DeviceDefault_Dialog_NoActionBar).apply {
            setContentView(player, android.view.ViewGroup.LayoutParams(width, width * 9 / 16))
            window?.setLayout(width, android.view.ViewGroup.LayoutParams.WRAP_CONTENT)
            setOnDismissListener { player.destroy() }
            show()
        }
    }

    // ---- Secrets (autorisation Epic, cookies des comptes) : clé AES du Keystore Android, mêmes noms que l'ancienne app ----
    private val secrets by lazy { activity.getSharedPreferences("secrets", Activity.MODE_PRIVATE) }

    private fun secretKey(): SecretKey {
        val ks = KeyStore.getInstance("AndroidKeyStore").apply { load(null) }
        (ks.getKey("games", null) as SecretKey?)?.let { return it }
        val gen = KeyGenerator.getInstance(KeyProperties.KEY_ALGORITHM_AES, "AndroidKeyStore")
        gen.init(KeyGenParameterSpec.Builder("games", KeyProperties.PURPOSE_ENCRYPT or KeyProperties.PURPOSE_DECRYPT)
            .setBlockModes(KeyProperties.BLOCK_MODE_GCM).setEncryptionPaddings(KeyProperties.ENCRYPTION_PADDING_NONE).build())
        return gen.generateKey()
    }

    private fun secretGet(key: String): String? = try {
        val bytes = Base64.decode(secrets.getString(key, null) ?: return null, Base64.NO_WRAP)
        val c = Cipher.getInstance("AES/GCM/NoPadding")
        c.init(Cipher.DECRYPT_MODE, secretKey(), GCMParameterSpec(128, bytes, 0, 12))
        String(c.doFinal(bytes, 12, bytes.size - 12), Charsets.UTF_8)
    } catch (e: Exception) { null }

    private fun secretSet(key: String, value: String?) {
        if (value == null) return secrets.edit().remove(key).apply()
        val c = Cipher.getInstance("AES/GCM/NoPadding")
        c.init(Cipher.ENCRYPT_MODE, secretKey())
        secrets.edit().putString(key, Base64.encodeToString(c.iv + c.doFinal(value.toByteArray()), Base64.NO_WRAP)).apply()
    }

    // ---- Cookies Riot d'un compte ----
    private val riotHosts = listOf("https://auth.riotgames.com", "https://authenticate.riotgames.com")

    private fun riotCookies(): String {
        val cm = CookieManager.getInstance()
        return JSONObject().apply { riotHosts.forEach { put(it, cm.getCookie(it) ?: "") } }.toString()
    }

    private fun setRiotCookies(saved: String?, invoke: Invoke) {
        val cm = CookieManager.getInstance()
        cm.removeAllCookies {
            val list = try { saved?.let { JSONObject(it) } } catch (_: Exception) { null }
            riotHosts.forEach { host ->
                list?.optString(host).orEmpty().split("; ").filter { it.contains('=') }
                    .forEach { cm.setCookie(host, "$it; Path=/; Secure; Max-Age=31536000") }
            }
            cm.flush()
            reply(invoke, true, null)
        }
    }

    // ---- Connexion sur les vraies pages de Riot / Epic (l'app ne voit jamais le mot de passe) ----
    private inner class Auth(val riot: Boolean, val silent: Boolean, val invoke: Invoke) : WebViewClient() {
        val view = WebView(activity)
        var dialog: Dialog? = null
        var done = false
        val timeout = Runnable { finish(null, "login") }

        init {
            view.settings.javaScriptEnabled = true
            view.settings.domStorageEnabled = true
            // Sans « ; wv », les pages de connexion ne voient pas une WebView intégrée.
            view.settings.userAgentString = view.settings.userAgentString.replace("; wv", "")
            CookieManager.getInstance().setAcceptThirdPartyCookies(view, true)
            view.webViewClient = this
        }

        fun start() {
            if (silent) main.postDelayed(timeout, 15_000)
            else dialog = Dialog(activity, android.R.style.Theme_DeviceDefault_NoActionBar).apply {
                setContentView(view)
                setOnCancelListener { finish(null, "cancel") }
                show()
            }
            view.loadUrl(if (riot) RIOT_URL else EPIC_URL)
        }

        fun finish(value: Any?, error: String?) {
            if (done) return
            done = true
            main.removeCallbacks(timeout)
            view.stopLoading()
            dialog?.dismiss()
            CookieManager.getInstance().flush()
            main.post { view.destroy() }
            reply(invoke, value, error)
        }

        /** Riot renvoie vers playvalorant.com/opt_in#access_token=…&id_token=… une fois connecté. */
        fun inspect(url: String?): Boolean {
            if (!riot || url == null || !url.startsWith("https://playvalorant.com/opt_in")) return false
            val params = url.substringAfter('#', "").split('&').mapNotNull {
                val kv = it.split('=', limit = 2)
                if (kv.size == 2) kv[0] to URLDecoder.decode(kv[1], "UTF-8") else null
            }.toMap()
            val access = params["access_token"]
            val id = params["id_token"]
            if (access != null && id != null) finish(JSONObject().put("access_token", access).put("id_token", id)
                .put("expires_in", params["expires_in"]?.toIntOrNull() ?: 3600), null)
            else finish(null, "login")
            return true
        }

        override fun shouldOverrideUrlLoading(v: WebView, request: WebResourceRequest) = inspect(request.url.toString())
        override fun onRenderProcessGone(v: WebView, detail: RenderProcessGoneDetail): Boolean { finish(null, "login"); return true }
        override fun onPageStarted(v: WebView, url: String?, favicon: android.graphics.Bitmap?) { inspect(url) }

        override fun onPageFinished(v: WebView, url: String?) {
            if (done || inspect(url) || url == null) return
            if (silent && riot && url.contains("authenticate.riotgames.com")) return finish(null, "login")
            if (riot || !url.contains("/id/api/redirect")) return
            v.evaluateJavascript("document.body.innerText") { result ->
                try {
                    val code = JSONObject(JSONTokener(result).nextValue() as String).optString("authorizationCode")
                    if (code.isNotEmpty()) finish(code, null)
                } catch (_: Exception) { }
            }
        }
    }

    companion object {
        const val RIOT_URL = "https://auth.riotgames.com/authorize?redirect_uri=https%3A%2F%2Fplayvalorant.com%2Fopt_in" +
            "&client_id=play-valorant-web-prod&response_type=token%20id_token&nonce=1&scope=account%20openid"
        const val EPIC_URL = "https://www.epicgames.com/id/login?redirectUrl=" +
            "https%3A%2F%2Fwww.epicgames.com%2Fid%2Fapi%2Fredirect%3FclientId%3D3f69e56c7649492c8cc29f1af08a8a12%26responseType%3Dcode"
    }
}

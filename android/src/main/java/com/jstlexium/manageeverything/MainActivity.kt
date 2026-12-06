package com.jstlexium.manageeverything

import android.app.Activity
import android.app.Dialog
import android.app.PendingIntent
import android.content.Intent
import android.content.pm.PackageInstaller
import android.graphics.Color
import android.net.Uri
import android.os.Build
import android.os.Bundle
import android.provider.Settings
import android.os.Handler
import android.os.Looper
import android.security.keystore.KeyGenParameterSpec
import android.security.keystore.KeyProperties
import android.util.Base64
import android.webkit.CookieManager
import android.webkit.JavascriptInterface
import android.webkit.RenderProcessGoneDetail
import android.webkit.WebResourceRequest
import android.webkit.WebView
import android.webkit.WebViewClient
import org.json.JSONArray
import org.json.JSONObject
import org.json.JSONTokener
import java.io.File
import java.net.HttpURLConnection
import java.net.URL
import java.net.URLDecoder
import java.security.KeyStore
import java.util.concurrent.Executors
import javax.crypto.Cipher
import javax.crypto.KeyGenerator
import javax.crypto.SecretKey
import javax.crypto.spec.GCMParameterSpec

// Coquille Android : même page web que l'iPhone (ios/App/web, copiée dans les assets) et même pont « native »
// (voir ios/App/AppDelegate.swift) : requêtes HTTP sans CORS, fichiers de cache, secrets chiffrés, pages de connexion Riot / Epic.
// Côté JS : window.android.post(id, json) ; réponse par nativeReply(id, [valeur, erreur]) (core.js).

typealias Reply = (Any?, String?) -> Unit

private val BG = Color.rgb(13, 13, 20)
private const val INSTALL_STATUS = "com.jstlexium.manageeverything.INSTALL_STATUS"

class MainActivity : Activity() {
    private lateinit var web: WebView
    private val main = Handler(Looper.getMainLooper())
    private val pool = Executors.newCachedThreadPool()
    private val dataFolder by lazy { File(filesDir, "data").apply { mkdirs() } }

    override fun onCreate(savedInstanceState: Bundle?) {
        super.onCreate(savedInstanceState)
        // Plantage : la cause est gardée puis montrée au lancement suivant (à copier et envoyer).
        if (!crashLogger) {
            crashLogger = true
            val previous = Thread.getDefaultUncaughtExceptionHandler()
            Thread.setDefaultUncaughtExceptionHandler { t, e ->
                try { crashFile.writeText(android.util.Log.getStackTraceString(e)) } catch (_: Throwable) { }
                previous?.uncaughtException(t, e)
            }
        }
        window.statusBarColor = BG
        window.navigationBarColor = BG
        web = WebView(this)
        web.setBackgroundColor(BG)
        web.settings.javaScriptEnabled = true
        web.settings.domStorageEnabled = true
        web.settings.mediaPlaybackRequiresUserGesture = false
        web.addJavascriptInterface(Bridge(), "android")
        // Sans WebChromeClient, alert() ne s'affiche pas (messages « Code envoyé », erreurs…).
        web.webChromeClient = android.webkit.WebChromeClient()
        web.webViewClient = object : WebViewClient() {
            // Liens hors de l'app : navigateur, comme une WebView sans client.
            override fun shouldOverrideUrlLoading(v: WebView, request: WebResourceRequest): Boolean {
                if (request.url.scheme == "file") return false
                try { startActivity(Intent(Intent.ACTION_VIEW, request.url)) } catch (_: Exception) { }
                return true
            }

            // Moteur de la page tué (mémoire faible) : sans ça Android ferme toute l'app ; on la relance.
            override fun onRenderProcessGone(v: WebView, detail: RenderProcessGoneDetail): Boolean {
                try { crashFile.writeText("Moteur WebView arrêté (${if (detail.didCrash()) "plantage" else "manque de mémoire"})") } catch (_: Exception) { }
                recreate()
                return true
            }
        }
        setContentView(web)
        web.loadUrl("file:///android_asset/index.html")
        showLastCrash()
    }

    private val crashFile get() = File(filesDir, "crash.txt")

    private fun showLastCrash() {
        val f = crashFile
        if (!f.exists()) return
        val text = f.readText()
        f.delete()
        android.app.AlertDialog.Builder(this)
            .setTitle("L'app s'est fermée la dernière fois")
            .setMessage(text.take(1500))
            .setPositiveButton("Copier") { _, _ ->
                getSystemService(android.content.ClipboardManager::class.java)
                    .setPrimaryClip(android.content.ClipData.newPlainText("crash", text))
            }
            .setNegativeButton("Fermer", null)
            .show()
    }

    @Deprecated("Retour système")
    override fun onBackPressed() {
        if (web.canGoBack()) web.goBack() else super.onBackPressed()
    }

    // ---- Pont JavaScript ----

    inner class Bridge {
        @JavascriptInterface
        fun post(id: Int, json: String) {
            val reply: Reply = { value, error ->
                val payload = JSONArray().put(value ?: JSONObject.NULL).put(error ?: JSONObject.NULL)
                main.post { web.evaluateJavascript("nativeReply($id,$payload)", null) }
            }
            val m = try { JSONObject(json) } catch (e: Exception) { return reply(null, "message invalide") }
            // Une exception dans un fil du pool fermerait toute l'app : elle devient une erreur côté JS.
            fun bg(block: () -> Unit) = pool.execute {
                try { block() } catch (e: Throwable) { reply(null, e.message ?: e.javaClass.simpleName) }
            }
            when (val action = m.optString("action")) {
                "http" -> bg { http(m, reply) }
                "read" -> bg { read(m.optString("name"), reply) }
                "write" -> bg {
                    val f = file(m.optString("name"))
                    val text = m.str("text")
                    if (text != null) f.writeText(text) else f.delete()
                    reply(true, null)
                }
                "secretGet" -> bg { reply(secretGet(m.optString("key")), null) }
                "secretSet" -> bg {
                    secretSet(m.optString("key"), m.str("value"))
                    reply(true, null)
                }
                "open" -> main.post {
                    try { startActivity(Intent(Intent.ACTION_VIEW, Uri.parse(m.optString("url")))) } catch (_: Exception) { }
                    reply(true, null)
                }
                // Jeux mobiles installés (ids des onglets) ; paquets déclarés dans <queries> du manifeste.
                "installedGames" -> reply(JSONArray(listOf(
                    "fortnite" to "com.epicgames.fortnite",
                    "wuwa" to "com.kurogame.wutheringwaves.global",
                    "zzz" to "com.HoYoverse.Nap",
                ).filter { (_, pkg) -> try { packageManager.getPackageInfo(pkg, 0); true } catch (_: Exception) { false } }.map { it.first }), null)
                "version" -> reply(packageManager.getPackageInfo(packageName, 0).versionName, null)
                "installApk" -> bg { installApk(m.optString("url"), reply) }
                "video" -> main.post {
                    showVideo(m.optString("html"))
                    reply(true, null)
                }
                // Favoris à surveiller en boutique (ShopJob) ; demande l'autorisation des notifications s'il y en a.
                // game = "fortnite" : favoris Fortnite {favorites: {id: nom}}, fichier à part.
                "watchShop" -> bg {
                    (if (m.optString("game") == "fortnite") ShopJob.fortniteFile(this@MainActivity) else ShopJob.watchFile(this@MainActivity))
                        .writeText(m.optString("data"))
                    ShopJob.schedule(this@MainActivity)
                    val hasFavs = (JSONObject(m.optString("data")).optJSONObject("favorites")?.length() ?: 0) > 0
                    if (hasFavs && Build.VERSION.SDK_INT >= 33
                        && checkSelfPermission("android.permission.POST_NOTIFICATIONS") != android.content.pm.PackageManager.PERMISSION_GRANTED) {
                        main.post { requestPermissions(arrayOf("android.permission.POST_NOTIFICATIONS"), 2) }
                    }
                    reply(true, null)
                }
                "riotAuth" -> main.post { Auth(riot = true, silent = !m.optBoolean("interactive"), reply).start() }
                "epicLogin" -> main.post { Auth(riot = false, silent = false, reply).start() }
                // shortcut: Android ne sait pas trier les cookies par site : efface tout sauf Riot (remis après) ; à affiner si gênant.
                "logout" -> main.post { setRiotCookies(riotCookies(), reply) }
                // Plusieurs comptes Riot : sans « set », les cookies Riot actuels ; avec, les remplace (null = aucun).
                "riotCookies" -> main.post { if (m.has("set")) setRiotCookies(m.str("set"), reply) else reply(riotCookies(), null) }
                else -> reply(null, "action inconnue : $action")
            }
        }
    }

    /** Mise à jour : télécharge l'APK de la release GitHub dans une session d'installation ; Android demande ensuite confirmation
     *  (status STATUS_PENDING_USER_ACTION reçu dans onNewIntent). Même clé de signature obligatoire, sinon Android refuse. */
    private fun installApk(url: String, reply: Reply) {
        if (!packageManager.canRequestPackageInstalls()) {
            main.post { startActivity(Intent(Settings.ACTION_MANAGE_UNKNOWN_APP_SOURCES, Uri.parse("package:$packageName"))) }
            return reply(null, "permission")
        }
        try {
            val installer = packageManager.packageInstaller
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
                val status = PendingIntent.getActivity(this, 0, Intent(this, MainActivity::class.java).setAction(INSTALL_STATUS), flags)
                session.commit(status.intentSender)
            }
            reply(true, null)
        } catch (e: Exception) {
            reply(null, e.message ?: "téléchargement impossible")
        }
    }

    override fun onNewIntent(intent: Intent) {
        super.onNewIntent(intent)
        if (intent.action == INSTALL_STATUS
            && intent.getIntExtra(PackageInstaller.EXTRA_STATUS, -1) == PackageInstaller.STATUS_PENDING_USER_ACTION) {
            @Suppress("DEPRECATION")
            intent.getParcelableExtra<Intent>(Intent.EXTRA_INTENT)?.let { startActivity(it) }
        }
    }

    /** Lecteur vidéo (YouTube) dans l'app, en fenêtre 16:9 ; retour ou toucher à côté = fermer.
     *  YouTube refuse un lecteur intégré sans page d'origine https (erreur 153) : page du JS chargée sous une adresse https locale. */
    private fun showVideo(html: String) {
        val player = WebView(this)
        player.setBackgroundColor(Color.BLACK)
        player.settings.javaScriptEnabled = true
        player.settings.mediaPlaybackRequiresUserGesture = false
        player.loadDataWithBaseURL("https://app.manage-everything.local/", html, "text/html", "utf-8", null)
        val width = resources.displayMetrics.widthPixels
        Dialog(this, android.R.style.Theme_DeviceDefault_Dialog_NoActionBar).apply {
            setContentView(player, android.view.ViewGroup.LayoutParams(width, width * 9 / 16))
            window?.setLayout(width, android.view.ViewGroup.LayoutParams.WRAP_CONTENT)
            setOnDismissListener { player.destroy() } // coupe le son
            show()
        }
    }

    /** Valeur texte, ou null si absente / null en JSON (optString renverrait « null »). */
    private fun JSONObject.str(key: String): String? = if (isNull(key)) null else optString(key)

    private fun http(m: JSONObject, reply: Reply) {
        try {
            val c = URL(m.optString("url")).openConnection() as HttpURLConnection
            c.connectTimeout = 30_000
            c.readTimeout = 30_000
            c.requestMethod = m.optString("method", "GET")
            m.optJSONObject("headers")?.let { h -> h.keys().forEach { c.setRequestProperty(it, h.optString(it)) } }
            m.str("body")?.let { body ->
                c.doOutput = true
                c.outputStream.use { it.write(body.toByteArray()) }
            }
            val status = c.responseCode
            val stream = if (status >= 400) c.errorStream else c.inputStream
            val text = stream?.use { it.readBytes().toString(Charsets.UTF_8) } ?: ""
            reply(JSONObject().put("status", status).put("text", text), null)
        } catch (e: Exception) {
            reply(null, "réseau : ${e.message}")
        }
    }

    private fun file(name: String) = File(dataFolder, name.replace("/", "_"))

    private fun read(name: String, reply: Reply) {
        val f = file(name)
        if (!f.exists()) return reply(null, null)
        reply(JSONObject().put("text", f.readText()).put("age", System.currentTimeMillis() - f.lastModified()), null)
    }

    // ---- Secrets (autorisation Epic) : chiffrés avec une clé AES du Keystore Android ----

    private val secrets by lazy { getSharedPreferences("secrets", MODE_PRIVATE) }

    private fun secretKey(): SecretKey {
        val ks = KeyStore.getInstance("AndroidKeyStore").apply { load(null) }
        (ks.getKey("games", null) as SecretKey?)?.let { return it }
        val gen = KeyGenerator.getInstance(KeyProperties.KEY_ALGORITHM_AES, "AndroidKeyStore")
        gen.init(
            KeyGenParameterSpec.Builder("games", KeyProperties.PURPOSE_ENCRYPT or KeyProperties.PURPOSE_DECRYPT)
                .setBlockModes(KeyProperties.BLOCK_MODE_GCM)
                .setEncryptionPaddings(KeyProperties.ENCRYPTION_PADDING_NONE)
                .build()
        )
        return gen.generateKey()
    }

    private fun secretGet(key: String): String? = try {
        val bytes = Base64.decode(secrets.getString(key, null) ?: return null, Base64.NO_WRAP)
        val c = Cipher.getInstance("AES/GCM/NoPadding")
        c.init(Cipher.DECRYPT_MODE, secretKey(), GCMParameterSpec(128, bytes, 0, 12))
        String(c.doFinal(bytes, 12, bytes.size - 12), Charsets.UTF_8)
    } catch (e: Exception) {
        null
    }

    private fun secretSet(key: String, value: String?) {
        if (value == null) return secrets.edit().remove(key).apply()
        val c = Cipher.getInstance("AES/GCM/NoPadding")
        c.init(Cipher.ENCRYPT_MODE, secretKey())
        val out = c.iv + c.doFinal(value.toByteArray())
        secrets.edit().putString(key, Base64.encodeToString(out, Base64.NO_WRAP)).apply()
    }

    // ---- Cookies Riot d'un compte (le JS garde ceux de chaque compte dans les secrets) ----
    // CookieManager ne donne que « nom=valeur » par adresse : remis sur la même adresse, valables 1 an (Riot juge lui-même).

    private val riotHosts = listOf("https://auth.riotgames.com", "https://authenticate.riotgames.com")

    private fun riotCookies(): String {
        val cm = CookieManager.getInstance()
        return JSONObject().apply { riotHosts.forEach { put(it, cm.getCookie(it) ?: "") } }.toString()
    }

    private fun setRiotCookies(saved: String?, reply: Reply) {
        val cm = CookieManager.getInstance()
        cm.removeAllCookies {
            val list = try { saved?.let { JSONObject(it) } } catch (_: Exception) { null }
            riotHosts.forEach { host ->
                list?.optString(host).orEmpty().split("; ").filter { it.contains('=') }
                    .forEach { cm.setCookie(host, "$it; Path=/; Secure; Max-Age=31536000") }
            }
            cm.flush()
            reply(true, null)
        }
    }

    // ---- Connexion sur les vraies pages de Riot / Epic (l'app ne voit jamais le mot de passe) ----

    private inner class Auth(val riot: Boolean, val silent: Boolean, val reply: Reply) : WebViewClient() {
        val view = WebView(this@MainActivity)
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
            if (silent) {
                // Connexion silencieuse avec les cookies déjà gardés : vue invisible, abandon au bout de 15 s.
                main.postDelayed(timeout, 15_000)
            } else {
                dialog = Dialog(this@MainActivity, android.R.style.Theme_DeviceDefault_NoActionBar).apply {
                    setContentView(view)
                    setOnCancelListener { finish(null, "cancel") }
                    show()
                }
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
            reply(value, error)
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
            if (access != null && id != null) {
                finish(JSONObject().put("access_token", access).put("id_token", id)
                    .put("expires_in", params["expires_in"]?.toIntOrNull() ?: 3600), null)
            } else {
                finish(null, "login")
            }
            return true
        }

        override fun shouldOverrideUrlLoading(v: WebView, request: WebResourceRequest) = inspect(request.url.toString())

        // Moteur tué : abandon de la connexion au lieu de fermer l'app.
        override fun onRenderProcessGone(v: WebView, detail: RenderProcessGoneDetail): Boolean {
            finish(null, "login")
            return true
        }

        override fun onPageStarted(v: WebView, url: String?, favicon: android.graphics.Bitmap?) {
            inspect(url)
        }

        override fun onPageFinished(v: WebView, url: String?) {
            if (done || inspect(url) || url == null) return
            // Silencieux et tombé sur la page de connexion : il faut se connecter à la main.
            if (silent && riot && url.contains("authenticate.riotgames.com")) return finish(null, "login")
            if (riot || !url.contains("/id/api/redirect")) return
            v.evaluateJavascript("document.body.innerText") { result ->
                try {
                    val text = JSONTokener(result).nextValue() as String
                    val code = JSONObject(text).optString("authorizationCode")
                    if (code.isNotEmpty()) finish(code, null)
                } catch (_: Exception) { }
            }
        }
    }

    companion object {
        private var crashLogger = false // une fois par processus (recreate() repasse par onCreate)
        const val RIOT_URL = "https://auth.riotgames.com/authorize?redirect_uri=https%3A%2F%2Fplayvalorant.com%2Fopt_in" +
            "&client_id=play-valorant-web-prod&response_type=token%20id_token&nonce=1&scope=account%20openid"
        const val EPIC_URL = "https://www.epicgames.com/id/login?redirectUrl=" +
            "https%3A%2F%2Fwww.epicgames.com%2Fid%2Fapi%2Fredirect%3FclientId%3D3f69e56c7649492c8cc29f1af08a8a12%26responseType%3Dcode"
    }
}

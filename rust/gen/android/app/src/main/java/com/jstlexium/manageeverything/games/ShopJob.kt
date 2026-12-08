package com.jstlexium.manageeverything.games

import android.app.Notification
import android.app.NotificationChannel
import android.app.NotificationManager
import android.app.PendingIntent
import android.app.job.JobInfo
import android.app.job.JobParameters
import android.app.job.JobScheduler
import android.app.job.JobService
import android.content.ComponentName
import android.content.Context
import android.content.Intent
import android.os.Handler
import android.os.Looper
import android.util.Base64
import android.webkit.CookieManager
import org.json.JSONArray
import org.json.JSONObject
import java.io.File
import java.net.HttpURLConnection
import java.net.URL
import java.util.concurrent.CountDownLatch
import java.util.concurrent.TimeUnit

// Favoris Valorant en boutique, app fermée : toutes les heures (réseau requis), Android relit la boutique du compte Riot ouvert
// avec ses cookies (comme la reconnexion silencieuse), puis notification + MP Discord (relais Cloudflare), une fois par offre.
// Le JS écrit data/shop-watch.json (compte, favoris par niveau de skin, liaison Discord) : action « watchShop ».

class ShopJob : JobService() {
    override fun onStartJob(params: JobParameters): Boolean {
        Thread {
            try { check(this) } catch (_: Exception) { }
            jobFinished(params, false)
        }.start()
        return true
    }

    override fun onStopJob(params: JobParameters) = true

    companion object {
        private const val JOB_ID = 1
        private const val PLATFORM = "eyJwbGF0Zm9ybVR5cGUiOiJQQyIsInBsYXRmb3JtT1MiOiJXaW5kb3dzIiwicGxhdGZvcm1PU1ZlcnNpb24iOiIxMC4wLjE5MDQyLjEuMjU2LjY0Yml0IiwicGxhdGZvcm1DaGlwc2V0IjoiVW5rbm93biJ9"
        private const val VP = "85ad13f7-3d1b-5128-9eb2-7cd8ee0b5741"

        fun watchFile(ctx: Context) = File(File(ctx.filesDir, "data"), "shop-watch.json")
        fun fortniteFile(ctx: Context) = File(File(ctx.filesDir, "data"), "fortnite-watch.json")

        /** Vérification horaire, gardée après un redémarrage du téléphone. */
        fun schedule(ctx: Context) {
            val js = ctx.getSystemService(JobScheduler::class.java)
            if (js.getPendingJob(JOB_ID) != null) return
            js.schedule(JobInfo.Builder(JOB_ID, ComponentName(ctx, ShopJob::class.java))
                .setRequiredNetworkType(JobInfo.NETWORK_TYPE_ANY)
                .setPeriodic(TimeUnit.HOURS.toMillis(1))
                .setPersisted(true)
                .build())
        }

        fun check(ctx: Context) {
            try { checkFortnite(ctx) } catch (_: Exception) { }
            val f = watchFile(ctx)
            if (!f.exists()) return
            val w = JSONObject(f.readText())
            val favs = w.optJSONObject("favorites") ?: return
            if (favs.length() == 0) return

            // Jeton Riot sans page : /authorize avec les cookies du compte ouvert renvoie vers …#access_token=…
            val cookies = mainThread { CookieManager.getInstance().getCookie("https://auth.riotgames.com") } ?: return
            val auth = URL(NativePlugin.RIOT_URL).openConnection() as HttpURLConnection
            auth.instanceFollowRedirects = false
            auth.setRequestProperty("Cookie", cookies)
            auth.responseCode
            val access = Regex("access_token=([^&]+)").find(auth.getHeaderField("Location") ?: "")?.groupValues?.get(1) ?: return
            val payload = String(Base64.decode(access.split('.')[1], Base64.URL_SAFE or Base64.NO_PADDING or Base64.NO_WRAP))
            val puuid = JSONObject(payload).optString("sub")
            if (puuid != w.optString("puuid")) return // autre compte ouvert depuis : sa région n'est pas connue ici

            val bearer = mapOf("Authorization" to "Bearer $access", "Content-Type" to "application/json")
            val ent = JSONObject(post("https://entitlements.auth.riotgames.com/api/token/v1", bearer, "{}")).getString("entitlements_token")
            val riot = bearer + mapOf("X-Riot-Entitlements-JWT" to ent, "X-Riot-ClientPlatform" to PLATFORM,
                "X-Riot-ClientVersion" to w.optString("clientVersion"))
            // v3 (POST) d'abord, v2 (GET) si Riot ne la connaît pas, comme le JS.
            val store = JSONObject(try { post("${w.optString("pd")}/store/v3/storefront/$puuid", riot, "{}") }
                catch (_: Exception) { post("${w.optString("pd")}/store/v2/storefront/$puuid", riot, null) })

            val panel = store.optJSONObject("SkinsPanelLayout") ?: JSONObject()
            val offers = mutableListOf<Pair<String, Int>>()
            panel.optJSONArray("SingleItemStoreOffers").objects().forEach { offers += item(it) to cost(it.optJSONObject("Cost")) }
            store.optJSONObject("BonusStore")?.optJSONArray("BonusStoreOffers").objects()
                .forEach { offers += item(it.optJSONObject("Offer")) to cost(it.optJSONObject("DiscountCosts")) }
            val hits = offers.filter { favs.has(it.first) }
            if (hits.isEmpty()) return

            // Une fois par offre : compte, fin des offres du jour arrondie à l'heure, niveaux.
            val ends = System.currentTimeMillis() / 1000 + panel.optLong("SingleItemOffersRemainingDurationInSeconds")
            val key = "$puuid:${Math.round(ends / 3600.0)}:${hits.map { it.first }.sorted()}"
            val prefs = ctx.getSharedPreferences("shop", Context.MODE_PRIVATE)
            if (prefs.getString("notified", null) == key) return
            prefs.edit().putString("notified", key).apply()

            val text = hits.joinToString("\n") { "${favs.optString(it.first)} · ${it.second} VP" }
            notify(ctx, "Favori en boutique : ${w.optString("player").substringBefore('#')}", text)
            val token = w.optString("discordToken")
            if (token.isNotEmpty()) {
                try {
                    post("${w.optString("relay")}/notify", mapOf("Content-Type" to "application/json"), JSONObject()
                        .put("discordId", w.optString("discordId")).put("token", token).put("player", w.optString("player"))
                        .put("levelIds", JSONArray(hits.map { it.first })).toString())
                } catch (_: Exception) { } // relais injoignable : la notification suffit
            }
        }

        /** Favoris Fortnite (ids de cosmétiques, minuscules) dans la boutique du jour, commune à tous : pas de compte. */
        private fun checkFortnite(ctx: Context) {
            val f = fortniteFile(ctx)
            if (!f.exists()) return
            val w = JSONObject(f.readText())
            val favs = w.optJSONObject("favorites") ?: return
            if (favs.length() == 0) return
            val shop = JSONObject(post("https://fortnite-api.com/v2/shop", emptyMap(), null)).optJSONObject("data") ?: return
            val ids = shop.optJSONArray("entries").objects().flatMap { e -> e.optJSONArray("brItems").objects() }
                .map { it.optString("id").lowercase() }.filter { favs.optString(it).isNotEmpty() }.distinct()
            val hits = shop.optJSONArray("entries").objects().mapNotNull { e ->
                val names = e.optJSONArray("brItems").objects().mapNotNull { favs.optString(it.optString("id").lowercase()).ifEmpty { null } }
                if (names.isEmpty()) null else "${names.distinct().joinToString(", ")} · ${e.optInt("finalPrice")} V-Bucks"
            }.distinct()
            if (hits.isEmpty()) return

            // Une fois par jour de boutique et par liste trouvée.
            val key = "${shop.optString("date").take(10)}:${hits.sorted()}"
            val prefs = ctx.getSharedPreferences("shop", Context.MODE_PRIVATE)
            if (prefs.getString("notified-fn", null) == key) return
            prefs.edit().putString("notified-fn", key).apply()
            notify(ctx, "Favori Fortnite en boutique", hits.joinToString("\n"), 2)
            val token = w.optString("discordToken")
            if (token.isNotEmpty()) {
                try {
                    post("${w.optString("relay")}/notify", mapOf("Content-Type" to "application/json"), JSONObject()
                        .put("discordId", w.optString("discordId")).put("token", token).put("game", "fortnite")
                        .put("cosmeticIds", JSONArray(ids)).toString())
                } catch (_: Exception) { } // relais injoignable : la notification suffit
            }
        }

        private fun notify(ctx: Context, title: String, text: String, id: Int = 1) {
            val nm = ctx.getSystemService(NotificationManager::class.java)
            nm.createNotificationChannel(NotificationChannel("shop", "Favoris en boutique", NotificationManager.IMPORTANCE_DEFAULT))
            val open = PendingIntent.getActivity(ctx, 1, Intent(ctx, MainActivity::class.java), PendingIntent.FLAG_IMMUTABLE)
            nm.notify(id, Notification.Builder(ctx, "shop")
                .setSmallIcon(android.R.drawable.btn_star_big_on)
                .setContentTitle(title)
                .setContentText(text)
                .setStyle(Notification.BigTextStyle().bigText(text))
                .setContentIntent(open)
                .setAutoCancel(true)
                .build())
        }

        /** POST avec `body`, GET sans. */
        private fun post(url: String, headers: Map<String, String>, body: String?): String {
            val c = URL(url).openConnection() as HttpURLConnection
            c.connectTimeout = 30_000
            c.readTimeout = 30_000
            headers.forEach { (k, v) -> c.setRequestProperty(k, v) }
            if (body != null) {
                c.requestMethod = "POST"
                c.doOutput = true
                c.outputStream.use { it.write(body.toByteArray()) }
            }
            if (c.responseCode >= 400) throw IllegalStateException("HTTP ${c.responseCode}")
            return c.inputStream.use { it.readBytes().toString(Charsets.UTF_8) }
        }

        private fun item(o: JSONObject?): String =
            (o?.optJSONArray("Rewards")?.optJSONObject(0)?.optString("ItemID")?.takeIf { it.isNotEmpty() } ?: o?.optString("OfferID") ?: "").lowercase()

        private fun cost(o: JSONObject?) = o?.optInt(VP) ?: 0

        private fun JSONArray?.objects(): List<JSONObject> =
            if (this == null) emptyList() else (0 until length()).mapNotNull { optJSONObject(it) }

        /** CookieManager se lit sur le fil principal. */
        private fun <T> mainThread(block: () -> T): T? {
            var result: T? = null
            val done = CountDownLatch(1)
            Handler(Looper.getMainLooper()).post {
                try { result = block() } catch (_: Exception) { }
                done.countDown()
            }
            done.await(10, TimeUnit.SECONDS)
            return result
        }
    }
}

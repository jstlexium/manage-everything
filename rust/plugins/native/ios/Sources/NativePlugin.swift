import Security
import Tauri
import UIKit
import WebKit

// Plugin « native » de l'app iPhone (Tauri) : reprise de l'ancienne coquille (ios/App/AppDelegate.swift) pour ce que la
// page ne peut pas faire seule : trousseau, pages de connexion Riot / Epic, cookies, vidéo, ancien stockage.
// Chaque commande répond { v: valeur } (src/mobile.rs le déballe) ; http / read / write / version sont faits en Rust.

typealias Reply = @MainActor (Any?, String?) -> Void

class NativePlugin: Plugin {


    private func args(_ invoke: Invoke) -> JSObject { (try? invoke.getArgs()) ?? [:] }

    private func reply(_ invoke: Invoke) -> Reply {
        return { value, error in
            if let error = error { invoke.reject(error) } else { invoke.resolve(["v": value] as JsonObject) }
        }
    }

    // MARK: - Trousseau

    private func secretQuery(_ key: String) -> [String: Any] {
        [kSecClass as String: kSecClassGenericPassword,
         kSecAttrService as String: "games",
         kSecAttrAccount as String: key]
    }

    @objc public func secretGet(_ invoke: Invoke) {
        var query = secretQuery(args(invoke).getString("key") ?? "")
        query[kSecReturnData as String] = true
        query[kSecMatchLimit as String] = kSecMatchLimitOne
        var out: AnyObject?
        let value = SecItemCopyMatching(query as CFDictionary, &out) == errSecSuccess
            ? (out as? Data).flatMap { String(data: $0, encoding: .utf8) } : nil
        invoke.resolve(["v": value] as JsonObject)
    }

    @objc public func secretSet(_ invoke: Invoke) {
        let a = args(invoke)
        let key = a.getString("key") ?? ""
        SecItemDelete(secretQuery(key) as CFDictionary)
        if let value = a.getString("value") {
            var add = secretQuery(key)
            add[kSecValueData as String] = Data(value.utf8)
            add[kSecAttrAccessible as String] = kSecAttrAccessibleAfterFirstUnlock
            SecItemAdd(add as CFDictionary, nil)
        }
        invoke.resolve(["v": true] as JsonObject)
    }

    @objc public func open(_ invoke: Invoke) {
        let s = args(invoke).getString("url") ?? ""
        DispatchQueue.main.async {
            if s.hasPrefix("https://") || s.hasPrefix("http://"), let url = URL(string: s) { UIApplication.shared.open(url) }
            invoke.resolve(["v": true] as JsonObject)
        }
    }

    // MARK: - Connexion sur les vraies pages de Riot / Epic (l'app ne voit jamais le mot de passe)

    @objc public func riotAuth(_ invoke: Invoke) {
        let interactive = args(invoke).getBool("interactive") ?? false
        DispatchQueue.main.async { self.auth(.riot, interactive: interactive, self.reply(invoke)) }
    }

    @objc public func epicLogin(_ invoke: Invoke) {
        DispatchQueue.main.async { self.auth(.epic, interactive: true, self.reply(invoke)) }
    }

    @MainActor private func auth(_ kind: AuthSession.Kind, interactive: Bool, _ reply: @escaping Reply) {
        guard let root = manager.viewController else { return reply(nil, "login") }
        let session = AuthSession(kind: kind, silent: !interactive)
        session.done = { value, error in
            _ = session // garde la session en vie jusqu'à la réponse
            reply(value, error)
        }
        if interactive {
            let page = UIViewController()
            page.view = session.webView
            page.title = kind == .riot ? "Riot Games" : "Epic Games"
            page.navigationItem.leftBarButtonItem = UIBarButtonItem(systemItem: .cancel, primaryAction: UIAction { _ in
                session.finish(nil, "cancel")
            })
            let nav = UINavigationController(rootViewController: page)
            nav.isModalInPresentation = true
            session.presented = nav
            root.present(nav, animated: true)
        } else {
            // Connexion silencieuse avec les cookies déjà gardés : vue invisible, abandon au bout de 15 s.
            session.webView.frame = CGRect(x: 0, y: 0, width: 2, height: 2)
            session.webView.alpha = 0.01
            root.view.addSubview(session.webView)
            session.timer = Timer.scheduledTimer(timeInterval: 15, target: session, selector: #selector(AuthSession.timeout),
                                                 userInfo: nil, repeats: false)
        }
        session.start()
    }

    /// Lecteur vidéo (YouTube) : page https locale, sinon YouTube refuse le lecteur intégré (erreur 153).
    @objc public func video(_ invoke: Invoke) {
        let html = args(invoke).getString("html") ?? ""
        DispatchQueue.main.async {
            let config = WKWebViewConfiguration()
            config.allowsInlineMediaPlayback = true
            config.mediaTypesRequiringUserActionForPlayback = []
            let player = WKWebView(frame: .zero, configuration: config)
            player.isOpaque = false
            player.backgroundColor = .black
            player.scrollView.isScrollEnabled = false
            player.loadHTMLString(html, baseURL: URL(string: "https://app.manage-everything.local/"))
            let page = UIViewController()
            page.view = player
            page.navigationItem.leftBarButtonItem = UIBarButtonItem(systemItem: .close, primaryAction: UIAction { [weak page] _ in
                page?.dismiss(animated: true)
            })
            let nav = UINavigationController(rootViewController: page)
            nav.overrideUserInterfaceStyle = .dark
            self.manager.viewController?.present(nav, animated: true)
            invoke.resolve(["v": true] as JsonObject)
        }
    }

    @objc public func logout(_ invoke: Invoke) {
        let site = args(invoke).getString("site") ?? ""
        DispatchQueue.main.async {
            let store = WKWebsiteDataStore.default()
            let types = WKWebsiteDataStore.allWebsiteDataTypes()
            store.fetchDataRecords(ofTypes: types) { records in
                let mine = records.filter { $0.displayName.contains(site) }
                store.removeData(ofTypes: types, for: mine) { invoke.resolve(["v": true] as JsonObject) }
            }
        }
    }

    /// Plusieurs comptes Riot : sans `set`, renvoie les cookies Riot actuels (JSON) ; avec `set`, les remplace (null = aucun).
    @objc public func riotCookies(_ invoke: Invoke) {
        let a = args(invoke)
        let set = a.keys.contains("set")
        let saved = a.getString("set")
        Task { @MainActor in
            let store = WKWebsiteDataStore.default().httpCookieStore
            let mine = await store.allCookies().filter { $0.domain.hasSuffix("riotgames.com") }
            guard set else {
                let list = mine.map { c -> [String: Any] in
                    var p: [String: Any] = ["name": c.name, "value": c.value, "domain": c.domain, "path": c.path,
                                            "secure": c.isSecure, "httpOnly": c.isHTTPOnly]
                    if let d = c.expiresDate { p["expires"] = d.timeIntervalSince1970 }
                    return p
                }
                let data = (try? JSONSerialization.data(withJSONObject: list)) ?? Data("[]".utf8)
                invoke.resolve(["v": String(decoding: data, as: UTF8.self)] as JsonObject)
                return
            }
            for c in mine { await store.deleteCookie(c) }
            let list = (saved?.data(using: .utf8)).flatMap { try? JSONSerialization.jsonObject(with: $0) } as? [[String: Any]] ?? []
            for p in list {
                var props: [HTTPCookiePropertyKey: Any] = [.name: p["name"] ?? "", .value: p["value"] ?? "",
                                                           .domain: p["domain"] ?? "", .path: p["path"] ?? "/"]
                if p["secure"] as? Bool == true { props[.secure] = "TRUE" }
                if p["httpOnly"] as? Bool == true { props[HTTPCookiePropertyKey("HttpOnly")] = "TRUE" }
                if let e = p["expires"] as? Double { props[.expires] = Date(timeIntervalSince1970: e) }
                if let c = HTTPCookie(properties: props) { await store.setCookie(c) }
            }
            invoke.resolve(["v": true] as JsonObject)
        }
    }

    /// Données de l'ancienne app (page en file://) : son localStorage, lu dans une vue cachée, une seule fois (core.js).
    private var legacy: LegacyReader?

    @objc public func legacyStorage(_ invoke: Invoke) {
        DispatchQueue.main.async {
            let reader = LegacyReader()
            self.legacy = reader
            reader.read { text in
                self.legacy = nil
                let obj = (text?.data(using: .utf8)).flatMap { try? JSONSerialization.jsonObject(with: $0) } as? [String: Any]
                invoke.resolve(["v": obj ?? [:]] as JsonObject)
            }
        }
    }
}

final class LegacyReader: NSObject, WKNavigationDelegate {
    private let view = WKWebView(frame: .zero, configuration: WKWebViewConfiguration())
    private var done: ((String?) -> Void)?

    func read(_ done: @escaping (String?) -> Void) {
        self.done = done
        let dir = FileManager.default.temporaryDirectory
        let page = dir.appendingPathComponent("legacy.html")
        try? Data("<!doctype html><meta charset=\"utf-8\">".utf8).write(to: page)
        view.navigationDelegate = self
        view.loadFileURL(page, allowingReadAccessTo: dir)
    }

    func webView(_ webView: WKWebView, didFinish navigation: WKNavigation!) {
        webView.evaluateJavaScript("JSON.stringify(Object.assign({}, localStorage))") { result, _ in
            self.done?(result as? String)
            self.done = nil
        }
    }

    func webView(_ webView: WKWebView, didFail navigation: WKNavigation!, withError error: Error) {
        done?(nil)
        done = nil
    }
}

@MainActor
final class AuthSession: NSObject, WKNavigationDelegate {
    enum Kind { case riot, epic }

    static let riotURL = "https://auth.riotgames.com/authorize?redirect_uri=https%3A%2F%2Fplayvalorant.com%2Fopt_in"
        + "&client_id=play-valorant-web-prod&response_type=token%20id_token&nonce=1&scope=account%20openid"
    static let epicURL = "https://www.epicgames.com/id/login?redirectUrl="
        + "https%3A%2F%2Fwww.epicgames.com%2Fid%2Fapi%2Fredirect%3FclientId%3D3f69e56c7649492c8cc29f1af08a8a12%26responseType%3Dcode"

    let kind: Kind
    let silent: Bool
    let webView: WKWebView
    var done: Reply?
    var timer: Timer?
    weak var presented: UIViewController?

    init(kind: Kind, silent: Bool) {
        self.kind = kind
        self.silent = silent
        let config = WKWebViewConfiguration()
        config.websiteDataStore = .default()
        webView = WKWebView(frame: .zero, configuration: config)
        webView.customUserAgent = "Mozilla/5.0 (iPhone; CPU iPhone OS 18_0 like Mac OS X) AppleWebKit/605.1.15 "
            + "(KHTML, like Gecko) Version/18.0 Mobile/15E148 Safari/604.1"
        super.init()
        webView.navigationDelegate = self
    }

    func start() {
        if let url = URL(string: kind == .riot ? AuthSession.riotURL : AuthSession.epicURL) {
            webView.load(URLRequest(url: url))
        }
    }

    @objc func timeout() { finish(nil, "login") }

    func finish(_ value: Any?, _ error: String?) {
        guard let reply = done else { return }
        done = nil
        timer?.invalidate()
        webView.stopLoading()
        webView.navigationDelegate = nil
        if silent { webView.removeFromSuperview() }
        presented?.dismiss(animated: true)
        reply(value, error)
    }

    /// Riot renvoie vers playvalorant.com/opt_in#access_token=…&id_token=… une fois connecté.
    private func inspect(_ url: URL?) -> Bool {
        guard kind == .riot, let url = url, url.absoluteString.hasPrefix("https://playvalorant.com/opt_in") else { return false }
        var params: [String: String] = [:]
        for part in (url.fragment ?? "").split(separator: "&") {
            let kv = part.split(separator: "=", maxSplits: 1).map(String.init)
            if kv.count == 2 { params[kv[0]] = kv[1].removingPercentEncoding ?? kv[1] }
        }
        if let access = params["access_token"], let id = params["id_token"] {
            finish(["access_token": access, "id_token": id, "expires_in": Int(params["expires_in"] ?? "") ?? 3600], nil)
        } else {
            finish(nil, "login")
        }
        return true
    }

    func webView(_ webView: WKWebView, decidePolicyFor navigationAction: WKNavigationAction,
                 decisionHandler: @escaping (WKNavigationActionPolicy) -> Void) {
        decisionHandler(inspect(navigationAction.request.url) ? .cancel : .allow)
    }

    func webView(_ webView: WKWebView, didReceiveServerRedirectForProvisionalNavigation navigation: WKNavigation!) {
        _ = inspect(webView.url)
    }

    func webView(_ webView: WKWebView, didFinish navigation: WKNavigation!) {
        if inspect(webView.url) { return }
        let url = webView.url?.absoluteString ?? ""
        // Silencieux et tombé sur la page de connexion : il faut se connecter à la main.
        if silent && kind == .riot && url.contains("authenticate.riotgames.com") {
            finish(nil, "login")
            return
        }
        guard kind == .epic, url.contains("/id/api/redirect") else { return }
        webView.evaluateJavaScript("document.body.innerText") { [weak self] result, _ in
            guard let self = self, let text = result as? String, let data = text.data(using: .utf8),
                  let json = (try? JSONSerialization.jsonObject(with: data)) as? [String: Any],
                  let code = json["authorizationCode"] as? String, !code.isEmpty else { return }
            self.finish(code, nil)
        }
    }
}

@_cdecl("init_plugin_native")
public func initPlugin() -> Plugin {
    return NativePlugin()
}

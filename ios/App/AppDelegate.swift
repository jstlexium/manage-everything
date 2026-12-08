import UIKit
import WebKit
import Security

// Coquille iOS : une page web (dossier web/) affichée plein écran, et un pont « native » pour ce qu'une page
// ne peut pas faire seule : requêtes HTTP sans CORS, fichiers de cache, trousseau, pages de connexion Riot / Epic.

@main
final class AppDelegate: UIResponder, UIApplicationDelegate {
    var window: UIWindow?

    func application(_ application: UIApplication,
                     didFinishLaunchingWithOptions launchOptions: [UIApplication.LaunchOptionsKey: Any]?) -> Bool {
        window = UIWindow(frame: UIScreen.main.bounds)
        window?.rootViewController = MainViewController()
        window?.makeKeyAndVisible()
        return true
    }
}

typealias Reply = @MainActor (Any?, String?) -> Void

final class MainViewController: UIViewController, WKScriptMessageHandlerWithReply {
    private var webView: WKWebView!

    private lazy var dataDir: URL = {
        let dir = FileManager.default.urls(for: .applicationSupportDirectory, in: .userDomainMask)[0]
            .appendingPathComponent("data", isDirectory: true)
        try? FileManager.default.createDirectory(at: dir, withIntermediateDirectories: true)
        return dir
    }()

    override func loadView() {
        let config = WKWebViewConfiguration()
        config.userContentController.addScriptMessageHandler(self, contentWorld: .page, name: "native")
        config.allowsInlineMediaPlayback = true
        config.mediaTypesRequiringUserActionForPlayback = []
        webView = WKWebView(frame: .zero, configuration: config)
        webView.isOpaque = false
        webView.backgroundColor = UIColor(red: 0.05, green: 0.05, blue: 0.08, alpha: 1)
        webView.scrollView.contentInsetAdjustmentBehavior = .never
        view = webView
    }

    override func viewDidLoad() {
        super.viewDidLoad()
        if let url = Bundle.main.url(forResource: "index", withExtension: "html", subdirectory: "web") {
            webView.loadFileURL(url, allowingReadAccessTo: url.deletingLastPathComponent())
        }
    }

    override var preferredStatusBarStyle: UIStatusBarStyle { .lightContent }

    // MARK: - Pont JavaScript

    func userContentController(_ userContentController: WKUserContentController, didReceive message: WKScriptMessage,
                               replyHandler: @escaping @MainActor @Sendable (Any?, String?) -> Void) {
        guard let body = message.body as? [String: Any], let action = body["action"] as? String else {
            replyHandler(nil, "message invalide")
            return
        }
        switch action {
        case "http": http(body, replyHandler)
        case "read": read(body["name"] as? String ?? "", replyHandler)
        case "write":
            if let text = body["text"] as? String {
                try? text.write(to: file(body["name"] as? String ?? ""), atomically: true, encoding: .utf8)
            } else {
                try? FileManager.default.removeItem(at: file(body["name"] as? String ?? ""))
            }
            replyHandler(true, nil)
        case "secretGet": replyHandler(secretGet(body["key"] as? String ?? ""), nil)
        case "secretSet":
            secretSet(body["key"] as? String ?? "", body["value"] as? String)
            replyHandler(true, nil)
        case "version": replyHandler(Bundle.main.infoDictionary?["CFBundleShortVersionString"] as? String, nil) // = VERSION (ios.yml)
        case "open":
            if let s = body["url"] as? String, let url = URL(string: s) { UIApplication.shared.open(url) }
            replyHandler(true, nil)
        case "video":
            showVideo(body["html"] as? String ?? "")
            replyHandler(true, nil)
        case "riotAuth": auth(.riot, interactive: body["interactive"] as? Bool ?? false, replyHandler)
        case "epicLogin": auth(.epic, interactive: true, replyHandler)
        case "logout": logout(body["site"] as? String ?? "", replyHandler)
        case "riotCookies": riotCookies(set: body.keys.contains("set"), body["set"] as? String, replyHandler)
        default: replyHandler(nil, "action inconnue : \(action)")
        }
    }

    private func http(_ b: [String: Any], _ reply: @escaping Reply) {
        guard let s = b["url"] as? String, let url = URL(string: s) else {
            reply(nil, "adresse invalide")
            return
        }
        var request = URLRequest(url: url, timeoutInterval: 30)
        request.httpMethod = b["method"] as? String ?? "GET"
        if let headers = b["headers"] as? [String: Any] {
            for (k, v) in headers { request.setValue("\(v)", forHTTPHeaderField: k) }
        }
        if let text = b["body"] as? String { request.httpBody = text.data(using: .utf8) }
        let ready = request
        Task {
            do {
                let (data, response) = try await URLSession.shared.data(for: ready)
                let status = (response as? HTTPURLResponse)?.statusCode ?? 0
                reply(["status": status, "text": String(decoding: data, as: UTF8.self)], nil)
            } catch {
                reply(nil, "réseau : \(error.localizedDescription)")
            }
        }
    }

    private func file(_ name: String) -> URL {
        dataDir.appendingPathComponent(name.replacingOccurrences(of: "/", with: "_"))
    }

    private func read(_ name: String, _ reply: Reply) {
        let url = file(name)
        guard let text = try? String(contentsOf: url, encoding: .utf8) else {
            reply(nil, nil)
            return
        }
        let modified = (try? url.resourceValues(forKeys: [.contentModificationDateKey]))?.contentModificationDate ?? Date()
        reply(["text": text, "age": Date().timeIntervalSince(modified) * 1000], nil)
    }

    // MARK: - Trousseau (autorisation Epic)

    private func secretQuery(_ key: String) -> [String: Any] {
        [kSecClass as String: kSecClassGenericPassword,
         kSecAttrService as String: "games",
         kSecAttrAccount as String: key]
    }

    private func secretGet(_ key: String) -> String? {
        var query = secretQuery(key)
        query[kSecReturnData as String] = true
        query[kSecMatchLimit as String] = kSecMatchLimitOne
        var out: AnyObject?
        guard SecItemCopyMatching(query as CFDictionary, &out) == errSecSuccess, let data = out as? Data else { return nil }
        return String(data: data, encoding: .utf8)
    }

    private func secretSet(_ key: String, _ value: String?) {
        SecItemDelete(secretQuery(key) as CFDictionary)
        guard let value = value else { return }
        var add = secretQuery(key)
        add[kSecValueData as String] = Data(value.utf8)
        add[kSecAttrAccessible as String] = kSecAttrAccessibleAfterFirstUnlock
        SecItemAdd(add as CFDictionary, nil)
    }

    // MARK: - Connexion sur les vraies pages de Riot / Epic (l'app ne voit jamais le mot de passe)

    private func auth(_ kind: AuthSession.Kind, interactive: Bool, _ reply: @escaping Reply) {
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
            present(nav, animated: true)
        } else {
            // Connexion silencieuse avec les cookies déjà gardés : vue invisible, abandon au bout de 15 s.
            session.webView.frame = CGRect(x: 0, y: 0, width: 2, height: 2)
            session.webView.alpha = 0.01
            view.addSubview(session.webView)
            session.timer = Timer.scheduledTimer(timeInterval: 15, target: session, selector: #selector(AuthSession.timeout),
                                                 userInfo: nil, repeats: false)
        }
        session.start()
    }

    /// Lecteur vidéo (YouTube) dans l'app. YouTube refuse un lecteur intégré sans page d'origine https (erreur 153) :
    /// la page vient du JS (core.js, openYouTube) et est chargée sous une adresse https locale.
    private func showVideo(_ html: String) {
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
        present(nav, animated: true)
    }

    private func logout(_ site: String, _ reply: @escaping Reply) {
        let store = WKWebsiteDataStore.default()
        let types = WKWebsiteDataStore.allWebsiteDataTypes()
        store.fetchDataRecords(ofTypes: types) { records in
            let mine = records.filter { $0.displayName.contains(site) }
            store.removeData(ofTypes: types, for: mine) { reply(true, nil) }
        }
    }

    /// Plusieurs comptes Riot : sans `set`, renvoie les cookies Riot actuels (JSON) ; avec `set`, remplace les cookies Riot
    /// par ceux donnés (null = aucun). Le JS garde ceux de chaque compte dans le trousseau.
    private func riotCookies(set: Bool, _ saved: String?, _ reply: @escaping Reply) {
        let store = WKWebsiteDataStore.default().httpCookieStore
        Task {
            let mine = await store.allCookies().filter { $0.domain.hasSuffix("riotgames.com") }
            guard set else {
                let list = mine.map { c -> [String: Any] in
                    var p: [String: Any] = ["name": c.name, "value": c.value, "domain": c.domain, "path": c.path,
                                            "secure": c.isSecure, "httpOnly": c.isHTTPOnly]
                    if let d = c.expiresDate { p["expires"] = d.timeIntervalSince1970 }
                    return p
                }
                let data = (try? JSONSerialization.data(withJSONObject: list)) ?? Data("[]".utf8)
                reply(String(decoding: data, as: UTF8.self), nil)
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
            reply(true, nil)
        }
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

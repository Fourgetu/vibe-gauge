import Foundation
import Security
import SwiftUI

private enum CPABillingError: Error { case link, response, keychain }

private final class CPARequestDelegate: NSObject, URLSessionTaskDelegate {
    func urlSession(_ session: URLSession, task: URLSessionTask, willPerformHTTPRedirection response: HTTPURLResponse,
                    newRequest request: URLRequest, completionHandler: @escaping (URLRequest?) -> Void) {
        completionHandler(nil)
    }
}

private enum CPABilling {
    static func requestURL(_ link: String) throws -> URL {
        let input = link.trimmingCharacters(in: .whitespacesAndNewlines)
        guard input.utf8.count <= 8192, !input.contains("\\"), input.rangeOfCharacter(from: .controlCharacters) == nil,
              var u = URLComponents(string: input),
              u.scheme?.lowercased() == "https", let host = u.host, !host.isEmpty, u.user == nil, u.password == nil,
              u.fragment == nil, u.percentEncodedPath == "/v0/resource/plugins/cpa-key-billing/public" else { throw CPABillingError.link }
        let tokens = (u.queryItems ?? []).filter { $0.name == "token" }
        guard tokens.count == 1, let token = tokens[0].value, !token.isEmpty, token.count <= 1024,
              token.rangeOfCharacter(from: .whitespacesAndNewlines.union(.controlCharacters)) == nil else { throw CPABillingError.link }
        let unreserved = CharacterSet(charactersIn: "ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789-._~")
        guard let encoded = token.addingPercentEncoding(withAllowedCharacters: unreserved) else { throw CPABillingError.link }
        u.percentEncodedQuery = "data=1&range=today&page_size=1&token=" + encoded
        guard let url = u.url else { throw CPABillingError.link }
        return url
    }
    static var credential: [String: Any] {
        [kSecClass as String: kSecClassGenericPassword, kSecAttrService as String: "VibeGauge.CPABilling",
         kSecAttrAccount as String: "public-bill"]
    }
    static func saved() throws -> String? {
        var q = credential
        q[kSecReturnData as String] = true
        var data: CFTypeRef?
        let status = SecItemCopyMatching(q as CFDictionary, &data)
        if status == errSecItemNotFound { return nil }
        guard status == errSecSuccess, let bytes = data as? Data, let value = String(data: bytes, encoding: .utf8)
        else { throw CPABillingError.keychain }
        return value
    }
    static func save(_ value: String) throws {
        let attributes = [kSecValueData as String: Data(value.utf8)]
        var status = SecItemUpdate(credential as CFDictionary, attributes as CFDictionary)
        if status == errSecItemNotFound {
            var add = credential.merging(attributes) { _, new in new }
            add[kSecAttrAccessible as String] = kSecAttrAccessibleWhenUnlockedThisDeviceOnly
            status = SecItemAdd(add as CFDictionary, nil)
        }
        guard status == errSecSuccess else { throw CPABillingError.keychain }
    }
    static func remove() throws {
        let status = SecItemDelete(credential as CFDictionary)
        guard status == errSecSuccess || status == errSecItemNotFound else { throw CPABillingError.keychain }
    }
    struct Summary: Decodable { let tokens: Int64; let requests: Int64; let cost_usd: Double? }
    struct Report: Decodable {
        let range: String, summary_range: String, summary: Summary
        let quota: [String: Double]
        let windows: Bool
        enum Keys: String, CodingKey { case range, summary_range, summary, quota }
        init(from decoder: Decoder) throws {
            let c = try decoder.container(keyedBy: Keys.self)
            range = try c.decode(String.self, forKey: .range)
            summary_range = try c.decode(String.self, forKey: .summary_range)
            summary = try c.decode(Summary.self, forKey: .summary)
            guard range == "today", ["selected","lifetime"].contains(summary_range),
                  summary.tokens >= 0, summary.requests >= 0 else { throw CPABillingError.response }
            // The quota object also contains text and timestamps. Decode only billing fields.
            let fields = try c.decodeIfPresent(CPAQuota.self, forKey: .quota)
            quota = fields?.values ?? [:]
            windows = fields?.windows ?? false
        }
    }
    private struct Field: CodingKey {
        var stringValue: String
        var intValue: Int? { nil }
        init(stringValue: String) { self.stringValue = stringValue }
        init?(intValue: Int) { return nil }
    }
    private struct CPAQuota: Decodable {
        let windows: Bool
        let values: [String: Double]
        init(from decoder: Decoder) throws {
            let c = try decoder.container(keyedBy: Field.self)
            windows = try c.decodeIfPresent(Bool.self, forKey: Field(stringValue: "windows")) ?? false
            var result = [String: Double]()
            for prefix in ["total","daily","weekly","monthly"] {
                for suffix in ["_spent_usd","_limit_usd"] {
                    let name = prefix + suffix
                    result[name] = try c.decodeIfPresent(Double.self, forKey: Field(stringValue: name))
                }
            }
            values = result
        }
    }
    static func fetch(_ url: URL) async throws -> Report {
        let config = URLSessionConfiguration.ephemeral
        config.timeoutIntervalForRequest = 12
        config.httpShouldSetCookies = false
        config.urlCredentialStorage = nil
        config.urlCache = nil
        let session = URLSession(configuration: config, delegate: CPARequestDelegate(), delegateQueue: nil)
        defer { session.invalidateAndCancel() }
        let (bytes, response) = try await session.bytes(from: url)
        guard let http = response as? HTTPURLResponse, http.statusCode == 200,
              response.expectedContentLength <= 524288 else { throw CPABillingError.response }
        var data = Data()
        for try await byte in bytes {
            guard data.count < 524288 else { throw CPABillingError.response }
            data.append(byte)
        }
        return try JSONDecoder().decode(Report.self, from: data)
    }
}

struct CPABillingView: View {
    @State private var link = ""
    @State private var report: CPABilling.Report?
    @State private var site = ""
    @State private var error = ""
    @State private var busy = false
    @State private var generation = 0
    private func money(_ value: Double) -> String { value.formatted(.number.precision(.fractionLength(2...6))) + " USD" }
    private func quotaText(_ key: String, used: Double, limit: Double?) -> String {
        let names = ["total": L("总额度","Total"), "daily": L("日额度","Daily"), "weekly": L("周额度","Weekly"), "monthly": L("月额度","Monthly")]
        let prefix = (names[key] ?? key) + " · " + L("已用 ", "Used ") + money(used)
        guard let limit else { return prefix }
        guard limit > 0 else { return prefix + " · " + L("不限额", "Unlimited") }
        return prefix + " / " + money(limit) + " · " + L("剩余 ", "Left ") + money(max(0, limit - used))
    }
    var body: some View {
        VStack(alignment: .leading, spacing: 5) {
            Text("CPA Key Billing").font(.caption.bold())
            if !site.isEmpty { Text(site).font(.caption2).foregroundStyle(.secondary) }
            if let r = report {
                let scope = r.summary_range == "lifetime" ? L("累计", "Lifetime") : L("今日", "Today")
                Text("\(scope) · \(r.summary.tokens.formatted()) Token · \(r.summary.requests.formatted()) " + L("次请求", "requests"))
                if let cost = r.summary.cost_usd { Text(L("已结算 ", "Settled ") + money(cost)) }
                ForEach(r.windows ? ["total","daily","weekly","monthly"] : ["total"], id: \.self) { key in
                    if let used = r.quota[key + "_spent_usd"] {
                        Text(quotaText(key, used: used, limit: r.quota[key + "_limit_usd"]))
                    }
                }
            }
            if !error.isEmpty { Text(error).foregroundStyle(.orange) }
            SecureField(L("CPA 账单分享链接", "CPA billing share link"), text: $link)
            HStack {
                Button(L("连接并保存", "Connect and save")) { Task { await load(candidate: link) } }.disabled(link.isEmpty || busy)
                if !site.isEmpty {
                    Button(L("刷新", "Refresh")) { Task { await load() } }.disabled(busy)
                    Button(L("移除", "Remove")) {
                        do { try CPABilling.remove(); generation += 1; busy = false; site = ""; report = nil; error = ""; link = "" }
                        catch { self.error = L("无法移除钥匙串记录", "Could not remove Keychain entry") }
                    }.disabled(busy)
                }
            }
        }.font(.caption).task {
            await load()
            while !Task.isCancelled {
                do { try await Task.sleep(for: .seconds(60)) } catch { return }
                await load()
            }
        }
    }
    @MainActor private func load(candidate: String? = nil) async {
        guard !busy else { return }
        busy = true; generation += 1
        let version = generation
        defer { if generation == version { busy = false } }
        do {
            let value = try candidate ?? CPABilling.saved()
            guard let value else { return }
            let url = try CPABilling.requestURL(value)
            if candidate == nil { site = url.host ?? "" }
            let fresh = try await CPABilling.fetch(url)
            guard generation == version, !Task.isCancelled else { return }
            if candidate != nil { try CPABilling.save(value); link = "" }
            site = url.host ?? ""; report = fresh; error = ""
        } catch {
            guard generation == version, !Task.isCancelled else { return }
            if candidate == nil { report = nil }
            self.error = L("无法读取或保存 CPA 账单，请检查分享链接、网络及钥匙串权限。", "Could not read or save the bill. Check the link, connection and Keychain access.")
        }
    }
}

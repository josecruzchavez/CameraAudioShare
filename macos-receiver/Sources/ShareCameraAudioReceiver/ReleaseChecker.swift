import Combine
import Foundation
import OSLog

@MainActor
final class ReleaseChecker: ObservableObject {
    struct Update: Identifiable {
        let version: String
        let url: URL

        var id: String { version }
    }

    enum CheckError: LocalizedError {
        case requestFailed
        case httpStatus(Int)
        case invalidRelease
        case invalidInstalledVersion
        case alreadyChecking

        var errorDescription: String? {
            switch self {
            case .requestFailed:
                return "No se pudo conectar con GitHub. Revisa la conexión e inténtalo de nuevo."
            case .httpStatus(let status):
                return "GitHub respondió con el estado HTTP \(status). Inténtalo de nuevo más tarde."
            case .invalidRelease:
                return "GitHub devolvió información de versión de macOS no válida."
            case .invalidInstalledVersion:
                return "La versión instalada de GDW-CameraAudioShare no es válida."
            case .alreadyChecking:
                return "La búsqueda de actualizaciones ya está en curso."
            }
        }
    }

    private struct LatestRelease: Decodable {
        let htmlURL: String
        let body: String?

        enum CodingKeys: String, CodingKey {
            case htmlURL = "html_url"
            case body
        }
    }

    static let shared = ReleaseChecker()
    static let checkInterval: TimeInterval = 72 * 60 * 60

    @Published private(set) var availableUpdate: Update?
    @Published private(set) var isChecking = false

    let installedVersion: String?

    private let defaults = UserDefaults.standard
    private let session: URLSession
    private let logger = Logger(
        subsystem: "com.gdw.sharecameraaudio.receiver",
        category: "updates"
    )
    private let lastCheckKey = "releaseChecker.lastCheck"
    private let cachedVersionKey = "releaseChecker.version"
    private let cachedURLKey = "releaseChecker.url"
    private var timer: Timer?

    private init() {
        installedVersion = Bundle.main.object(
            forInfoDictionaryKey: "CFBundleShortVersionString"
        ) as? String

        let configuration = URLSessionConfiguration.ephemeral
        configuration.httpShouldSetCookies = false
        configuration.httpCookieAcceptPolicy = .never
        session = URLSession(configuration: configuration)
        availableUpdate = Self.readCachedUpdate(
            defaults: defaults,
            currentVersion: installedVersion
        )
    }

    func start() {
        guard timer == nil else { return }
        timer = Timer.scheduledTimer(
            withTimeInterval: Self.checkInterval,
            repeats: true
        ) { [weak self] _ in
            Task { @MainActor [weak self] in
                await self?.checkIfDue()
            }
        }
        timer?.tolerance = 60 * 60
        Task { await checkIfDue() }
    }

    func checkIfDue() async {
        if let lastCheck = defaults.object(forKey: lastCheckKey) as? Date,
           Date().timeIntervalSince(lastCheck) < Self.checkInterval {
            return
        }
        _ = await check(force: false)
    }

    func checkNow() async -> Result<Update?, CheckError> {
        await check(force: true)
    }

    nonisolated static func isNewer(_ candidate: String, than installed: String) -> Bool {
        guard let candidateVersion = numericVersion(candidate),
              let installedVersion = numericVersion(installed) else {
            return false
        }
        for (candidatePart, installedPart) in zip(candidateVersion, installedVersion) {
            if candidatePart != installedPart {
                return candidatePart > installedPart
            }
        }
        return false
    }

    nonisolated static func macOSVersion(fromReleaseNotes body: String) -> String? {
        for sourceLine in body.split(whereSeparator: { $0.isNewline }) {
            let line = sourceLine
                .replacingOccurrences(of: "*", with: "")
                .replacingOccurrences(of: "`", with: "")
                .trimmingCharacters(in: .whitespacesAndNewlines)
            guard let separator = line.firstIndex(of: ":") else { continue }
            let label = line[..<separator].trimmingCharacters(in: .whitespacesAndNewlines)
            guard label.caseInsensitiveCompare("macOS Receiver") == .orderedSame else {
                continue
            }

            var version = line[line.index(after: separator)...]
                .trimmingCharacters(in: .whitespacesAndNewlines)
            if version.hasPrefix("v") || version.hasPrefix("V") {
                version.removeFirst()
            }
            return numericVersion(version) == nil ? nil : version
        }
        return nil
    }

    private func check(force: Bool) async -> Result<Update?, CheckError> {
        guard !isChecking else {
            return recordFailure(.alreadyChecking)
        }
        if !force,
           let lastCheck = defaults.object(forKey: lastCheckKey) as? Date,
           Date().timeIntervalSince(lastCheck) < Self.checkInterval {
            return .success(availableUpdate)
        }
        guard let installedVersion,
              Self.numericVersion(installedVersion) != nil else {
            return recordFailure(.invalidInstalledVersion)
        }
        guard let endpoint = URL(string:
            "https://api.github.com/repos/josecruzchavez/CameraAudioShare/releases/latest"
        ) else {
            return recordFailure(.invalidRelease)
        }

        isChecking = true
        defaults.set(Date(), forKey: lastCheckKey)
        defer { isChecking = false }

        var request = URLRequest(
            url: endpoint,
            cachePolicy: .reloadIgnoringLocalCacheData,
            timeoutInterval: 15
        )
        request.setValue("application/vnd.github+json", forHTTPHeaderField: "Accept")
        request.setValue("GDW-CameraAudioShare", forHTTPHeaderField: "User-Agent")

        do {
            let (data, response) = try await session.data(for: request)
            guard let response = response as? HTTPURLResponse else {
                return recordFailure(.requestFailed)
            }
            guard response.statusCode == 200 else {
                return recordFailure(.httpStatus(response.statusCode))
            }
            guard let release = try? JSONDecoder().decode(LatestRelease.self, from: data),
                  let url = URL(string: release.htmlURL),
                  Self.isTrustedReleaseURL(url),
                  let version = release.body.flatMap(Self.macOSVersion(fromReleaseNotes:)) else {
                return recordFailure(.invalidRelease)
            }

            let update = Self.isNewer(version, than: installedVersion)
                ? Update(version: version, url: url)
                : nil
            cache(update)
            return .success(update)
        } catch {
            return recordFailure(.requestFailed)
        }
    }

    private func cache(_ update: Update?) {
        availableUpdate = update
        if let update {
            defaults.set(update.version, forKey: cachedVersionKey)
            defaults.set(update.url.absoluteString, forKey: cachedURLKey)
        } else {
            defaults.removeObject(forKey: cachedVersionKey)
            defaults.removeObject(forKey: cachedURLKey)
        }
    }

    private func recordFailure(_ error: CheckError) -> Result<Update?, CheckError> {
        logger.error("Release check failed: \(error.localizedDescription, privacy: .public)")
        return .failure(error)
    }

    private static func readCachedUpdate(
        defaults: UserDefaults,
        currentVersion: String?
    ) -> Update? {
        guard let currentVersion,
              let version = defaults.string(forKey: "releaseChecker.version"),
              isNewer(version, than: currentVersion),
              let address = defaults.string(forKey: "releaseChecker.url"),
              let url = URL(string: address),
              isTrustedReleaseURL(url) else {
            return nil
        }
        return Update(version: version, url: url)
    }

    private nonisolated static func numericVersion(_ value: String) -> [Int]? {
        let withoutPrefix = value.hasPrefix("v") || value.hasPrefix("V")
            ? String(value.dropFirst())
            : value
        let components = withoutPrefix.split(separator: ".", omittingEmptySubsequences: false)
        guard components.count == 3 else { return nil }
        var numbers: [Int] = []
        for component in components {
            guard !component.isEmpty,
                  component.allSatisfy(\.isNumber),
                  let number = Int(component) else {
                return nil
            }
            numbers.append(number)
        }
        return numbers
    }

    private nonisolated static func isTrustedReleaseURL(_ url: URL) -> Bool {
        url.scheme?.lowercased() == "https"
            && url.host?.lowercased() == "github.com"
            && url.path.hasPrefix("/josecruzchavez/CameraAudioShare/releases/")
    }
}

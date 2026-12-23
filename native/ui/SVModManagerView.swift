import SwiftUI
import UIKit
import UniformTypeIdentifiers
import WebKit

// ---- Shared JSON Models (aligned 1:1 with SVMono.GameFixes/ModControlStore.cs) --

struct SVQuarantinedInfo: Codable {
    var reason: String
    var phase: String
    var timestamp: Int64
}

struct SVModControlConfig: Codable {
    var autoCompatEnabled: Bool = true
    var autoRepairShaders: Bool = true
    var disabledModIds: [String] = []
    var quarantined: [String: SVQuarantinedInfo] = [:]
    // Kept so saving from this screen doesn't wipe what the game itself tracks.
    var lastEngineVersion: Int? = nil
    var sentinelRules: Int? = nil
}

struct SVModCompatEntry: Codable {
    var id: String
    var name: String
    var version: String?
    var path: String?
    var status: String
    var summary: String
    var rewrites: Int
    var actions: [String]
    var warnings: [String]
    var errors: [String]
}

struct SVModCompatReport: Codable {
    var gameVersion: String
    var smapiVersion: String?
    var engineVersion: Int
    var updatedAt: Int64
    var mods: [String: SVModCompatEntry]
}

struct SVInstalledMod: Identifiable {
    var id: String // UniqueID
    var name: String
    var author: String
    var version: String
    var description: String
    var folderURL: URL
    var topFolderName: String
    var isContentPack: Bool
    var contentPackFor: String?
    var enabled: Bool
    var quarantined: SVQuarantinedInfo?
    var report: SVModCompatEntry?
    var nexusModId: Int?
    var sourceLabel: String? // "LCModHub" / "N网工坊" / nil
}

final class SVModStore: ObservableObject {
    @Published var mods: [SVInstalledMod] = []
    @Published var config = SVModControlConfig()
    @Published var report: SVModCompatReport?
    @Published var statusBanner: String?
    @Published var etc2CacheMB: Double = 0.0

    // LCModHub bidirectional bridge state
    @Published var lcModHubConnected = false
    @Published var lcModHubVersion: String?
    @Published var lcModHubSyncedCount = 0
    @Published var installedNexusModIds: Set<Int> = []
    @Published var lcModHubInstalledNexusIds: Set<Int> = []
    @Published var pendingLCModHubDownloads: [URL] = []
    @Published var downloaderConnections: Int = 6

    var docsURL: URL { URL(fileURLWithPath: String(cString: sv_bridge_get_documents_dir())) }
    var modsURL: URL { URL(fileURLWithPath: String(cString: sv_bridge_get_mods_dir())) }
    var dotnetURL: URL { URL(fileURLWithPath: String(cString: sv_bridge_get_dotnet_dir())) }
    var controlURL: URL { docsURL.appendingPathComponent("mods_control.json") }
    var reportURL: URL { docsURL.appendingPathComponent("mods_compat_report.json") }

    func reload() {
        let migrated = SVLCModHubBridge.shared.migrateLegacyCapitalModsIfNeeded(gameDocsURL: docsURL, modsURL: modsURL)
        if migrated > 0 {
            statusBanner = "Moved \(migrated) mods from the old Documents/Mods folder into Documents/mods!"
        }
        downloaderConnections = SVLCModHubBridge.shared.readSharedDownloaderConnections(gameDocsURL: docsURL)
        loadControlConfig()
        loadCompatReport()
        scanInstalledModsAsync()
    }

    func updateDownloaderConnections(_ count: Int) {
        let clamped = max(1, min(8, count))
        downloaderConnections = clamped
        SVLCModHubBridge.shared.saveSharedDownloaderConnections(clamped, gameDocsURL: docsURL)
    }

    private func loadControlConfig() {
        if let data = try? Data(contentsOf: controlURL),
           let cfg = try? JSONDecoder().decode(SVModControlConfig.self, from: data) {
            config = cfg
        } else {
            config = SVModControlConfig()
        }
    }

    func saveControlConfig() {
        let enc = JSONEncoder()
        enc.outputFormatting = [.prettyPrinted, .sortedKeys]
        if let data = try? enc.encode(config) {
            try? data.write(to: controlURL, options: .atomic)
        }
    }

    private func loadCompatReport() {
        if let data = try? Data(contentsOf: reportURL),
           let rep = try? JSONDecoder().decode(SVModCompatReport.self, from: data) {
            report = rep
        } else {
            report = nil
        }
    }

    private func scanInstalledModsAsync() {
        let targetDocsURL = docsURL
        let targetModsURL = modsURL
        let disabledSet = Set(config.disabledModIds.map { $0.lowercased() })
        var reportByLower: [String: SVModCompatEntry] = [:]
        if let rep = report {
            for (k, v) in rep.mods { reportByLower[k.lowercased()] = v }
        }
        var quarantinedByLower: [String: SVQuarantinedInfo] = [:]
        for (k, v) in config.quarantined { quarantinedByLower[k.lowercased()] = v }

        DispatchQueue.global(qos: .userInitiated).async {
            let fm = FileManager.default
            let bridge = SVLCModHubBridge.shared
            let lcSnap = bridge.loadLCModHubRecords(gameDocsURL: targetDocsURL)
            let inGameMeta = bridge.loadInGameMeta(gameDocsURL: targetDocsURL)
            let pendingDownloads = bridge.pendingLCModHubDownloads(gameDocsURL: targetDocsURL)

            // Index LCModHub records by top-level folder name & SMAPI UniqueID
            var lcByFolder: [String: SVLCModHubRecordSummary] = [:]
            var lcByUniqueId: [String: SVLCModHubRecordSummary] = [:]
            var lcNxIds = Set<Int>()
            for rec in lcSnap.records {
                for fn in rec.deployedFolders {
                    lcByFolder[fn.lowercased()] = rec
                }
                for uid in rec.smapiUniqueIds {
                    lcByUniqueId[uid.lowercased()] = rec
                }
                if rec.nexusModId > 0 && rec.enabled && !rec.isExternal {
                    lcNxIds.insert(rec.nexusModId)
                }
            }

            var found: [SVInstalledMod] = []
            var allNxIds = Set<Int>()
            var lcMatchedCount = 0

            if let enumerator = fm.enumerator(
                at: targetModsURL,
                includingPropertiesForKeys: [.isDirectoryKey],
                options: [.skipsHiddenFiles]
            ) {
                let modsPrefix = targetModsURL.standardizedFileURL.path.hasSuffix("/")
                    ? targetModsURL.standardizedFileURL.path
                    : targetModsURL.standardizedFileURL.path + "/"

                while let fileURL = enumerator.nextObject() as? URL {
                    let name = fileURL.lastPathComponent
                    if name == ".svcompat_cache" || name == ".svetc2_cache" || name == "__MACOSX" {
                        enumerator.skipDescendants()
                        continue
                    }
                    guard name.lowercased() == "manifest.json" else { continue }
                    guard let raw = try? String(contentsOf: fileURL, encoding: .utf8) else { continue }
                    let cleaned = Self.stripJsonCommentsAndTrailingCommas(raw)
                    guard let data = cleaned.data(using: .utf8),
                          let dict = try? JSONSerialization.jsonObject(with: data) as? [String: Any] else { continue }

                    let folder = fileURL.deletingLastPathComponent()
                    let folderStd = folder.standardizedFileURL.path
                    let relPath = folderStd.hasPrefix(modsPrefix) ? String(folderStd.dropFirst(modsPrefix.count)) : folder.lastPathComponent
                    let topFolder = relPath.split(separator: "/").first.map(String.init) ?? folder.lastPathComponent

                    let uniqueId = (dict["UniqueID"] as? String) ?? folder.lastPathComponent
                    let modName = (dict["Name"] as? String) ?? uniqueId
                    let author = (dict["Author"] as? String) ?? "Unknown author"
                    let version = (dict["Version"] as? String) ?? "?"
                    let desc = (dict["Description"] as? String) ?? ""
                    let cpFor = (dict["ContentPackFor"] as? [String: Any])?["UniqueID"] as? String
                    let lowId = uniqueId.lowercased()
                    let lowTop = topFolder.lowercased()

                    let lcMatch = lcByUniqueId[lowId] ?? lcByFolder[lowTop] ?? lcByFolder[folder.lastPathComponent.lowercased()]
                    let inGameMatch = inGameMeta[lowTop] ?? inGameMeta[folder.lastPathComponent.lowercased()]

                    var nxId: Int? = SVLCModHubBridge.parseNexusModId(fromUpdateKeys: dict["UpdateKeys"])
                    if nxId == nil, let lcm = lcMatch, lcm.nexusModId > 0 { nxId = lcm.nexusModId }
                    if nxId == nil, let igm = inGameMatch, igm.nexusModId > 0 { nxId = igm.nexusModId }
                    if let validNx = nxId, validNx > 0 {
                        allNxIds.insert(validNx)
                    }

                    var srcLabel: String? = nil
                    if let lcm = lcMatch, !lcm.isExternal {
                        srcLabel = "LCModHub"
                        lcMatchedCount += 1
                        if let validNx = nxId, validNx > 0 { lcNxIds.insert(validNx) }
                    } else if inGameMatch != nil {
                        srcLabel = "Nexus"
                    }

                    found.append(SVInstalledMod(
                        id: uniqueId,
                        name: modName,
                        author: author,
                        version: version,
                        description: desc,
                        folderURL: folder,
                        topFolderName: topFolder,
                        isContentPack: cpFor != nil,
                        contentPackFor: cpFor,
                        enabled: !disabledSet.contains(lowId),
                        quarantined: quarantinedByLower[lowId],
                        report: reportByLower[lowId],
                        nexusModId: nxId,
                        sourceLabel: srcLabel
                    ))
                }
            } else {
                allNxIds = lcNxIds
            }

            // Also include any Nexus IDs from .sv_installed_meta.json whose top folder still exists on disk
            for (_, meta) in inGameMeta where meta.nexusModId > 0 {
                let p = targetModsURL.appendingPathComponent(meta.folderName).path
                if fm.fileExists(atPath: p) {
                    allNxIds.insert(meta.nexusModId)
                }
            }
            // Union with active LCModHub deployed records whose folder exists in Documents/mods
            for rec in lcSnap.records where rec.nexusModId > 0 && rec.enabled {
                let existsOnDisk = rec.deployedFolders.contains { fm.fileExists(atPath: targetModsURL.appendingPathComponent($0).path) }
                if existsOnDisk {
                    allNxIds.insert(rec.nexusModId)
                    if !rec.isExternal { lcNxIds.insert(rec.nexusModId) }
                }
            }

            found.sort { lhs, rhs in
                if (lhs.quarantined != nil) != (rhs.quarantined != nil) {
                    return lhs.quarantined != nil
                }
                return lhs.name.localizedCaseInsensitiveCompare(rhs.name) == .orderedAscending
            }

            let cacheMB = Self.computeEtc2CacheSizeMB(docsURL: targetDocsURL)
            let finalFound = found
            let finalAllNx = allNxIds
            let finalLcNx = lcNxIds
            let finalMatched = lcMatchedCount

            DispatchQueue.main.async {
                self.lcModHubConnected = lcSnap.connected
                self.lcModHubVersion = lcSnap.version
                self.pendingLCModHubDownloads = pendingDownloads
                self.mods = finalFound
                self.installedNexusModIds = finalAllNx
                self.lcModHubInstalledNexusIds = finalLcNx
                self.lcModHubSyncedCount = finalMatched
                self.etc2CacheMB = cacheMB
            }
        }
    }

    func toggleMod(_ mod: SVInstalledMod) {
        let low = mod.id.lowercased()
        if config.disabledModIds.contains(where: { $0.lowercased() == low }) {
            config.disabledModIds.removeAll { $0.lowercased() == low }
        } else {
            config.disabledModIds.append(mod.id)
        }
        saveControlConfig()
        reload()
        statusBanner = "Updated '\(mod.name)' (synced to mods_control.json / LCModHub). Restart the game to apply"
    }

    func unquarantine(_ mod: SVInstalledMod) {
        let keys = config.quarantined.keys.filter { $0.caseInsensitiveCompare(mod.id) == .orderedSame }
        for k in keys { config.quarantined.removeValue(forKey: k) }
        saveControlConfig()
        reload()
        statusBanner = "Un-quarantined '\(mod.name)'. It will be tried again next launch"
    }

    func deleteMod(_ mod: SVInstalledMod) {
        try? FileManager.default.removeItem(at: mod.folderURL)
        SVLCModHubBridge.shared.removeInGameMeta(gameDocsURL: docsURL, folderName: mod.topFolderName)
        reload()
        statusBanner = "Deleted mod '\(mod.name)'"
    }

    func clearCompatCache() {
        let cache = modsURL.appendingPathComponent(".svcompat_cache")
        try? FileManager.default.removeItem(at: cache)
        statusBanner = "Fix cache cleared. All mods will be checked again next launch"
    }

    private static func computeEtc2CacheSizeMB(docsURL: URL) -> Double {
        let cacheURL = docsURL.appendingPathComponent("svetc2_cache")
        guard let en = FileManager.default.enumerator(at: cacheURL, includingPropertiesForKeys: [.fileSizeKey]) else {
            return 0
        }
        var total: Int64 = 0
        while let u = en.nextObject() as? URL {
            if let sz = try? u.resourceValues(forKeys: [.fileSizeKey]).fileSize {
                total += Int64(sz)
            }
        }
        return Double(total) / (1024.0 * 1024.0)
    }

    func clearEtc2Cache() {
        sv_gl_clear_etc2_cache()
        etc2CacheMB = 0.0
        statusBanner = "Texture cache cleared. It will rebuild as large images load"
    }

    /// Extracts any supported archive (.zip / .rar / .7z / .tar.gz) into Documents/mods
    /// using the SMAPI-aware extractor, records metadata for LCModHub sync, and reloads the store.
    func installArchive(at archiveURL: URL,
                        fallbackName: String? = nil,
                        nexusModId: Int = 0,
                        modName: String? = nil,
                        author: String? = nil,
                        version: String? = nil,
                        pictureUrl: String? = nil,
                        removeSourceAfter: Bool = false,
                        completion: ((Bool, String) -> Void)? = nil) {
        let targetModsPath = modsURL.path
        let targetDocsURL = docsURL
        let fb = (fallbackName?.isEmpty == false ? fallbackName! : archiveURL.deletingPathExtension().lastPathComponent)

        DispatchQueue.global(qos: .userInitiated).async {
            let scoped = archiveURL.startAccessingSecurityScopedResource()
            defer {
                if scoped { archiveURL.stopAccessingSecurityScopedResource() }
                if removeSourceAfter { try? FileManager.default.removeItem(at: archiveURL) }
            }

            var errBuf = [CChar](repeating: 0, count: 512)
            var foldersBuf = [CChar](repeating: 0, count: 4096)
            let rc = archiveURL.path.withCString { aPtr in
                targetModsPath.withCString { dPtr in
                    fb.withCString { fPtr in
                        sv_archive_extract_mod_to_dir(aPtr, dPtr, fPtr, &foldersBuf, foldersBuf.count, &errBuf, errBuf.count)
                    }
                }
            }

            if rc == 0 {
                let rawFolders = String(cString: foldersBuf)
                let deployedFolders = rawFolders.split(separator: "\n").map(String.init).filter { !$0.isEmpty }
                if nexusModId > 0 || (modName?.isEmpty == false) {
                    SVLCModHubBridge.shared.recordInGameInstall(
                        gameDocsURL: targetDocsURL,
                        deployedFolders: deployedFolders,
                        nexusModId: nexusModId,
                        name: modName ?? fb,
                        author: author ?? "",
                        version: version ?? "",
                        pictureUrl: pictureUrl
                    )
                }
                let display = modName ?? archiveURL.lastPathComponent
                let folderSummary = deployedFolders.count == 1
                    ? " (folder: \(deployedFolders[0]))"
                    : " (\(deployedFolders.count) separate mod folders)"
                DispatchQueue.main.async {
                    self.reload()
                    let msg = "✅ Installed '\(display)' to Documents/mods\(folderSummary). Restart the game to apply!"
                    self.statusBanner = msg
                    completion?(true, msg)
                }
            } else {
                let errMsg = String(cString: errBuf)
                DispatchQueue.main.async {
                    let msg = "❌ Install failed: \(errMsg)"
                    self.statusBanner = msg
                    completion?(false, msg)
                }
            }
        }
    }

    func importZip(from url: URL) {
        statusBanner = "Installing \(url.lastPathComponent)..."
        installArchive(at: url, fallbackName: url.deletingPathExtension().lastPathComponent, removeSourceAfter: false)
    }

    // JSONC (UTF-8 BOM + // / /* */ comments + trailing commas) stripper for Stardew SMAPI manifest.json files.
    private static func stripJsonCommentsAndTrailingCommas(_ text: String) -> String {
        let strippedBom = text.hasPrefix("\u{FEFF}") ? String(text.dropFirst()) : text
        var noComments = ""
        var inString = false
        var escaped = false
        let chars = Array(strippedBom)
        var i = 0
        while i < chars.count {
            let c = chars[i]
            if inString {
                noComments.append(c)
                if escaped { escaped = false }
                else if c == "\\" { escaped = true }
                else if c == "\"" { inString = false }
                i += 1
            } else {
                if c == "\"" {
                    inString = true
                    noComments.append(c)
                    i += 1
                } else if c == "/" && i + 1 < chars.count && chars[i + 1] == "/" {
                    i += 2
                    while i < chars.count && chars[i] != "\n" { i += 1 }
                } else if c == "/" && i + 1 < chars.count && chars[i + 1] == "*" {
                    i += 2
                    while i + 1 < chars.count && !(chars[i] == "*" && chars[i + 1] == "/") { i += 1 }
                    i = min(chars.count, i + 2)
                } else {
                    noComments.append(c)
                    i += 1
                }
            }
        }

        // Remove trailing commas before } or ]
        var result = ""
        let c2 = Array(noComments)
        inString = false
        escaped = false
        var j = 0
        while j < c2.count {
            let c = c2[j]
            if inString {
                result.append(c)
                if escaped { escaped = false }
                else if c == "\\" { escaped = true }
                else if c == "\"" { inString = false }
            } else if c == "\"" {
                inString = true
                result.append(c)
            } else if c == "," {
                var k = j + 1
                while k < c2.count && (c2[k] == " " || c2[k] == "\t" || c2[k] == "\r" || c2[k] == "\n") {
                    k += 1
                }
                if k < c2.count && (c2[k] == "}" || c2[k] == "]") {
                    j += 1
                    continue
                }
                result.append(c)
            } else {
                result.append(c)
            }
            j += 1
        }
        return result
    }
}

// ---- Main SwiftUI Sheet -----------------------------------------------------

struct SVModManagerView: View {
    @ObservedObject var state: SVOverlayState
    @ObservedObject private var layoutStore = SVTouchLayoutStore.shared
    @StateObject private var store = SVModStore()
    @State private var selectedTab = 0
    @State private var searchQuery = ""
    @State private var showZipImporter = false
    @State private var expandedModId: String?

    private var importContentTypes: [UTType] {
        var types: [UTType] = [.zip, .archive, .data]
        if let rar = UTType(filenameExtension: "rar") { types.append(rar) }
        if let sz = UTType(filenameExtension: "7z") { types.append(sz) }
        return types
    }

    var body: some View {
        NavigationStack {
            VStack(spacing: 0) {
                Picker("Section", selection: $selectedTab) {
                    Text("Mods (\(store.mods.count))").tag(0)
                    Text("Nexus").tag(1)
                    Text("Touch & diagnostics").tag(2)
                }
                .pickerStyle(.segmented)
                .padding(.horizontal, 14)
                .padding(.vertical, 8)

                if let banner = store.statusBanner {
                    HStack {
                        Image(systemName: "info.circle.fill").foregroundColor(.orange)
                        Text(banner).font(.caption)
                        Spacer()
                        Button("Close") { store.statusBanner = nil }.font(.caption2)
                    }
                    .padding(.horizontal, 14)
                    .padding(.vertical, 6)
                    .background(Color.orange.opacity(0.14))
                }

                if selectedTab == 0 {
                    modManagerTab
                } else if selectedTab == 1 {
                    SVWorkshopTabView(store: store)
                } else {
                    diagnosticsAndTouchTab
                }
            }
            .navigationTitle("Stardew Valley · SVMono Mods")
            .navigationBarTitleDisplayMode(.inline)
            .toolbar {
                ToolbarItem(placement: .navigationBarLeading) {
                    Button {
                        showZipImporter = true
                    } label: {
                        Label("Import archive", systemImage: "square.and.arrow.down")
                    }
                }
                ToolbarItem(placement: .navigationBarTrailing) {
                    HStack(spacing: 12) {
                        Button {
                            SVOverlayHost.shared.openLayoutEditor()
                        } label: {
                            Label("Edit controls", systemImage: "gamecontroller.fill")
                        }
                        .tint(.orange)

                        Button("Back to game") { SVOverlayHost.shared.closeModManager() }
                            .fontWeight(.semibold)
                    }
                }
            }
        }
        .onAppear { store.reload() }
        .fileImporter(
            isPresented: $showZipImporter,
            allowedContentTypes: importContentTypes,
            allowsMultipleSelection: false
        ) { res in
            if case .success(let urls) = res, let first = urls.first {
                store.importZip(from: first)
            }
        }
    }

    private var filteredMods: [SVInstalledMod] {
        let q = searchQuery.trimmingCharacters(in: .whitespacesAndNewlines)
        if q.isEmpty { return store.mods }
        return store.mods.filter {
            $0.name.localizedCaseInsensitiveContains(q) ||
            $0.id.localizedCaseInsensitiveContains(q) ||
            $0.author.localizedCaseInsensitiveContains(q)
        }
    }

    private var modManagerTab: some View {
        List {
            Section {
                // LCModHub Bidirectional Bridge Status Row
                HStack(spacing: 10) {
                    Image(systemName: store.lcModHubConnected ? "link.circle.fill" : "shippingbox.circle")
                        .font(.title3)
                        .foregroundColor(store.lcModHubConnected ? .teal : .secondary)
                    VStack(alignment: .leading, spacing: 2) {
                        HStack(spacing: 6) {
                            Text(store.lcModHubConnected ? "Connected to LCModHub" : "Standalone mode (LCModHub not found)")
                                .font(.subheadline.weight(.semibold))
                            if let ver = store.lcModHubVersion, !ver.isEmpty {
                                Text("v\(ver)")
                                    .font(.system(size: 10, weight: .bold))
                                    .foregroundColor(.white)
                                    .padding(.horizontal, 5)
                                    .padding(.vertical, 1)
                                    .background(Capsule().fill(Color.teal))
                            }
                        }
                        Text(store.lcModHubConnected
                             ? "Shares Documents/mods both ways · from LCModHub: \(store.lcModHubSyncedCount) · same ⚡ \(store.downloaderConnections)-part engine + \(sv_archive_supports_universal_formats() == 1 ? "ZIP/RAR/7Z" : "ZIP")"
                             : "Built-in ⚡ \(store.downloaderConnections)-part downloader and \(sv_archive_supports_universal_formats() == 1 ? "ZIP/RAR/7Z unzipping" : "ZIP unzipping")")
                            .font(.caption2)
                            .foregroundColor(.secondary)
                    }
                    Spacer()
                }

                Toggle("Auto-compatibility fixes (AutoCompat v6)", isOn: Binding(
                    get: { store.config.autoCompatEnabled },
                    set: {
                        store.config.autoCompatEnabled = $0
                        store.saveControlConfig()
                        store.statusBanner = "AutoCompat setting saved. Restart the game to apply"
                    }
                ))
                Toggle("Automatic shader and lighting fixes (GLES 3.0 translation)", isOn: Binding(
                    get: { store.config.autoRepairShaders },
                    set: {
                        store.config.autoRepairShaders = $0
                        sv_gl_set_auto_repair_shaders($0 ? 1 : 0)
                        store.saveControlConfig()
                        store.statusBanner = "Shader setting saved. New shaders use it now (restart to apply fully)"
                    }
                ))
                shaderCompatSummaryRow
                HStack {
                    Button("Refresh") { store.reload() }
                    Spacer()
                    Button("Clear fix cache") { store.clearCompatCache() }
                        .foregroundColor(.orange)
                }
                .buttonStyle(.borderless)
            } header: {
                Text("SMAPI 4.5.2 + Mono 9 interpreter (no JIT needed) · LCModHub link")
            }

            if !store.pendingLCModHubDownloads.isEmpty {
                Section("LCModHub downloads (one-tap install)") {
                    ForEach(store.pendingLCModHubDownloads.prefix(8), id: \.path) { dlURL in
                        HStack {
                            Image(systemName: "doc.zipper").foregroundColor(.teal)
                            Text(dlURL.lastPathComponent)
                                .font(.caption)
                                .lineLimit(1)
                            Spacer()
                            Button("Import") {
                                store.importZip(from: dlURL)
                            }
                            .buttonStyle(.bordered)
                            .tint(.teal)
                            .font(.caption2)
                        }
                    }
                }
            }

            Section {
                TextField("Search installed mods by name / UniqueID / author", text: $searchQuery)
                    .textFieldStyle(.roundedBorder)

                if filteredMods.isEmpty {
                    VStack(spacing: 8) {
                        Text("No mods in Documents/mods")
                            .font(.subheadline).foregroundColor(.secondary)
                        Text("Tap 'Import archive' at the top left (ZIP/RAR/7Z), copy mod folders into Documents/mods with the Files app, or use the Nexus tab.")
                            .font(.caption).foregroundColor(.secondary).multilineTextAlignment(.center)
                    }
                    .frame(maxWidth: .infinity)
                    .padding(.vertical, 20)
                } else {
                    ForEach(filteredMods) { mod in
                        modRow(mod)
                    }
                }
            } header: {
                Text("Installed mods (restart the game after changing a switch)")
            }
        }
    }

    @ViewBuilder
    private var shaderCompatSummaryRow: some View {
        let stats: (Int32, Int32, Int32, Int32) = {
            var tr: Int32 = 0, rep: Int32 = 0, fail: Int32 = 0, rt: Int32 = 0
            sv_gl_get_shader_compat_stats(&tr, &rep, &fail, &rt)
            return (tr, rep, fail, rt)
        }()
        HStack(spacing: 8) {
            Image(systemName: stats.2 == 0 ? "wand.and.stars" : "exclamationmark.triangle.fill")
                .font(.caption)
                .foregroundColor(stats.2 == 0 ? .green : .orange)
            Text("GLES 3.0 engine: translated \(stats.0) shaders · repaired \(stats.1) times · protected \(stats.3) render targets" + (stats.2 > 0 ? " · errors \(stats.2)" : ""))
                .font(.caption2)
                .foregroundColor(.secondary)
                .monospacedDigit()
            Spacer()
        }
    }

    @ViewBuilder
    private func modRow(_ mod: SVInstalledMod) -> some View {
        VStack(alignment: .leading, spacing: 6) {
            HStack(alignment: .center, spacing: 10) {
                VStack(alignment: .leading, spacing: 2) {
                    HStack(spacing: 6) {
                        Text(mod.name).font(.headline)
                        statusPill(mod)
                        if let src = mod.sourceLabel {
                            pill(src, src == "LCModHub" ? .teal : .purple)
                        }
                    }
                    Text("\(mod.id) · v\(mod.version) · \(mod.author)")
                        .font(.caption2)
                        .foregroundColor(.secondary)
                }
                Spacer()
                Toggle("", isOn: Binding(
                    get: { mod.enabled },
                    set: { _ in store.toggleMod(mod) }
                ))
                .labelsHidden()
            }
            .contentShape(Rectangle())
            .onTapGesture {
                withAnimation {
                    expandedModId = (expandedModId == mod.id) ? nil : mod.id
                }
            }

            if expandedModId == mod.id {
                VStack(alignment: .leading, spacing: 6) {
                    if !mod.description.isEmpty {
                        Text(mod.description).font(.caption).foregroundColor(.secondary)
                    }
                    HStack(spacing: 10) {
                        Text("Folder: mods/\(mod.topFolderName)").font(.caption2).foregroundColor(.secondary)
                        if let nxId = mod.nexusModId, nxId > 0 {
                            Text("Nexus #\(nxId)").font(.caption2).foregroundColor(.teal)
                        }
                    }
                    if let cp = mod.contentPackFor {
                        Text("Content pack for: \(cp)").font(.caption2).foregroundColor(.blue)
                    }
                    if let q = mod.quarantined {
                        VStack(alignment: .leading, spacing: 4) {
                            Text("🛑 Turned off after a crash: \(q.reason)").font(.caption).foregroundColor(.red)
                            Button("Turn back on and retry") { store.unquarantine(mod) }
                                .buttonStyle(.borderedProminent)
                                .tint(.orange)
                                .font(.caption)
                        }
                    }
                    if let rep = mod.report {
                        if !rep.summary.isEmpty {
                            Text("Status: \(rep.summary)").font(.caption)
                        }
                        ForEach(rep.actions, id: \.self) { act in
                            Text("🔧 \(act)").font(.caption2).foregroundColor(.green)
                        }
                        ForEach(rep.warnings, id: \.self) { warn in
                            Text("⚠️ \(warn)").font(.caption2).foregroundColor(.orange)
                        }
                        ForEach(rep.errors, id: \.self) { err in
                            Text("❌ \(err)").font(.caption2).foregroundColor(.red)
                        }
                    }
                    HStack {
                        Spacer()
                        Button(role: .destructive) {
                            store.deleteMod(mod)
                        } label: {
                            Label("Delete mod", systemImage: "trash").font(.caption)
                        }
                        .buttonStyle(.borderless)
                    }
                }
                .padding(.top, 4)
            }
        }
        .padding(.vertical, 4)
    }

    @ViewBuilder
    private func statusPill(_ mod: SVInstalledMod) -> some View {
        if mod.quarantined != nil {
            pill("Crashed", .red)
        } else if !mod.enabled {
            pill("Off", .gray)
        } else if let rep = mod.report {
            if rep.rewrites > 0 {
                pill("Fixed \(rep.rewrites) ", .green)
            } else if rep.status == "failed" {
                pill("failed to load", .red)
            } else if rep.status == "ok" {
                pill("OK", .teal)
            } else {
                pill("Not loaded yet", .blue)
            }
        } else if mod.isContentPack {
            pill("Content pack", .indigo)
        }
    }

    private func pill(_ text: String, _ color: Color) -> some View {
        Text(text)
            .font(.system(size: 10, weight: .bold))
            .foregroundColor(.white)
            .padding(.horizontal, 6)
            .padding(.vertical, 2)
            .background(Capsule().fill(color))
    }

    private var diagnosticsAndTouchTab: some View {
        List {
            Section("On-screen controls and layout") {
                Toggle("Mobile style", isOn: Binding(
                    get: { state.mobileStyle },
                    set: { state.setMobileStyle($0) }
                ))
                Text("Hides the mouse cursor and shows only a joystick, two buttons and a small menu button. Open your inventory to get back here.")
                    .font(.caption2)
                    .foregroundColor(.secondary)
                Button {
                    SVOverlayHost.shared.openLayoutEditor()
                } label: {
                    HStack(spacing: 10) {
                        Image(systemName: "gamecontroller.fill")
                            .font(.title3)
                            .foregroundColor(.orange)
                        VStack(alignment: .leading, spacing: 2) {
                            Text("Open the visual button editor")
                                .font(.body.weight(.semibold))
                                .foregroundColor(.primary)
                            Text("Drag to move · change size/see-through per button · add or remove any button (now \(layoutStore.controls.count))")
                                .font(.caption2)
                                .foregroundColor(.secondary)
                        }
                        Spacer()
                        Image(systemName: "chevron.right")
                            .font(.caption.weight(.bold))
                            .foregroundColor(.secondary)
                    }
                }

                VStack(alignment: .leading, spacing: 6) {
                    Text("Button style").font(.caption).foregroundColor(.secondary)
                    Picker("Button style", selection: $layoutStore.theme) {
                        ForEach(SVHudTheme.allCases) { t in
                            Text(t.displayName).tag(t)
                        }
                    }
                    .pickerStyle(.segmented)
                }

                DisclosureGroup("Control presets (5 layouts)") {
                    ForEach(SVLayoutPreset.allCases) { preset in
                        Button {
                            layoutStore.applyPreset(preset)
                            state.showToast("Preset applied: \(preset.displayName)", duration: 2.0)
                        } label: {
                            VStack(alignment: .leading, spacing: 2) {
                                Text(preset.displayName)
                                    .font(.subheadline.weight(.semibold))
                                    .foregroundColor(.primary)
                                Text(preset.subtitle)
                                    .font(.caption2)
                                    .foregroundColor(.secondary)
                            }
                            .padding(.vertical, 2)
                        }
                    }
                }

                Picker("Control mode", selection: $state.controlMode) {
                    Text("Mixed (tap + on-screen controls)").tag(0)
                    Text("On-screen controls only").tag(1)
                    Text("Tap-to-move first (hides stick/D-pad)").tag(2)
                }
                VStack(alignment: .leading) {
                    Text("Joystick dead zone: \(Int((state.joystickDeadzone * 100).rounded()))%").font(.caption)
                    Slider(value: $state.joystickDeadzone, in: 0.2...0.7, step: 0.05)
                    Text("How far you push before your farmer moves. Raise it if the stick feels twitchy.")
                        .font(.caption2)
                        .foregroundColor(.secondary)
                }
                Toggle("Walk when the joystick is pushed lightly", isOn: $state.joystickLightPushWalks)
                Toggle("Auto-attack nearby monsters in the mines", isOn: $state.autoAttackEnabled)
                Toggle("Light vibration on button press", isOn: $layoutStore.hapticsEnabled)
                Toggle("Snap to grid while editing", isOn: $layoutStore.snapToGrid)
                VStack(alignment: .leading) {
                    Text("See-through level for all buttons: \(Int(state.hudOpacity * 100))%").font(.caption)
                    Slider(value: $state.hudOpacity, in: 0.25...1.0)
                }
                VStack(alignment: .leading) {
                    Text("Size of all buttons: \(Int(state.hudScale * 100))%").font(.caption)
                    Slider(value: $state.hudScale, in: 0.7...1.35)
                }
                Button("Reset to the default controls") { state.resetDefaults() }
            }

            Section("Performance, memory and display") {
                SVDiagnosticsTelemetryRows()
                VStack(alignment: .leading, spacing: 6) {
                    Text("Frame rate limit and battery saving (applies right away)").font(.caption).foregroundColor(.secondary)
                    Picker("Frame rate limit and battery saving (applies right away)", selection: $state.targetFpsMode) {
                        Text("30 saver").tag(3)
                        Text("40 balanced").tag(2)
                        Text("60 standard").tag(0)
                        Text("120 smooth").tag(1)
                    }
                    .pickerStyle(.segmented)
                    Text("The game runs at normal speed in every mode. 30/40 uses much less power and keeps the phone cooler; 120 uses ProMotion to smooth the camera.")
                        .font(.caption2)
                        .foregroundColor(.secondary)
                    Toggle("Lower frame rate when hot (recommended)", isOn: $state.autoThermalGuard)
                    Text("If the phone gets warm, the frame rate drops to 40/30 FPS (game speed stays the same) and goes back up once it cools.")
                        .font(.caption2)
                        .foregroundColor(.secondary)
                }
                Picker("View and menu size (applies right away)", selection: $state.viewScalePreset) {
                    Text("Automatic (recommended)").tag(0)
                    Text("Close-up, big menus (largest buttons)").tag(1)
                    Text("Handheld style (balanced)").tag(2)
                    Text("Wide view / medium menus").tag(3)
                    Text("Widest view / small PC menus").tag(4)
                    Text("Custom sliders").tag(5)
                }
                if state.viewScalePreset == 5 {
                    VStack(alignment: .leading) {
                        Text("Game zoom: \(Int(state.customZoomLevel * 100))%").font(.caption)
                        Slider(value: $state.customZoomLevel, in: 0.75...2.0, step: 0.05)
                    }
                    VStack(alignment: .leading) {
                        Text("Menu size: \(Int(state.customUiScale * 100))%").font(.caption)
                        Slider(value: $state.customUiScale, in: 0.75...1.5, step: 0.05)
                    }
                }
                Text("Saved permanently (stays after sleeping and restarting; pinch zoom and in-game zoom are saved too).")
                    .font(.caption2)
                    .foregroundColor(.secondary)
                Picker("Resolution (applies right away · saved)", selection: $state.renderResolutionMode) {
                    Text("Coolest ~600p (\(Self.resolutionPreviewText(mode: 3)))").tag(3)
                    Text("Smooth ~720p (\(Self.resolutionPreviewText(mode: 1)))").tag(1)
                    Text("Balanced 2x (\(Self.resolutionPreviewText(mode: 0))) (recommended)").tag(0)
                    Text("Sharp ~1080p (\(Self.resolutionPreviewText(mode: 4)))").tag(4)
                    Text("Full native (\(Self.resolutionPreviewText(mode: 2)))").tag(2)
                }
                SVDiagnosticsResolutionRow()
                Text("Applies right away and is saved. Dropping to 720p / 600p takes a lot of load off the phone and keeps it cooler.")
                    .font(.caption2)
                    .foregroundColor(.secondary)
                Picker("Art quality (applies after restart)", selection: $state.textureQualityMode) {
                    Text("High (recommended: sharp menus/text/characters + full-size portraits)").tag(0)
                    Text("Lossless (for phones with 12 GB+ memory)").tag(1)
                    Text("Memory saver (for huge 500+ mod packs)").tag(2)
                }
                SVDiagnosticsMemoryRows()
                Button {
                    state.requestMemoryPurge()
                } label: {
                    Label("Free up memory now", systemImage: "sparkles")
                        .font(.body.weight(.semibold))
                }
                .tint(.green)

                HStack {
                    Text("ETC2 texture cache")
                    Spacer()
                    Text(String(format: "%.1f MB", store.etc2CacheMB))
                        .foregroundColor(.secondary)
                        .monospacedDigit()
                }
                Button(role: .destructive) {
                    store.clearEtc2Cache()
                } label: {
                    Label("Clear texture cache", systemImage: "internaldrive")
                }
            }

            Section("Startup and troubleshooting (applies after restart)") {
                SVFlagToggleRow(title: "Turn off JIT, always use the interpreter (DISABLE_JIT)", flagURL: store.dotnetURL.appendingPathComponent("DISABLE_JIT"))
                SVFlagToggleRow(title: "Plain game without SMAPI (DISABLE_SMAPI)", flagURL: store.dotnetURL.appendingPathComponent("DISABLE_SMAPI"))
                SVFlagToggleRow(title: "Detailed Mono log (verbose)", flagURL: store.dotnetURL.appendingPathComponent("verbose"))
                SVFlagToggleRow(title: "Let the mine level number sit under the Dynamic Island and corners, like on PC (FULL_WIDTH_HUD)", flagURL: store.dotnetURL.appendingPathComponent("FULL_WIDTH_HUD"))
                SVFlagToggleRow(title: "Pause YouTube, music and other apps' audio while the game plays, instead of mixing with it (SOLO_AUDIO, after a restart)", flagURL: store.dotnetURL.appendingPathComponent("SOLO_AUDIO"))
            }

            Section("Saves and logs") {
                NavigationLink("View logs (SMAPI / console / bridge)") {
                    SVLogViewerView(store: store)
                }
            }
        }
    }

    private static func resolutionPreviewText(mode: Int) -> String {
        var w: Int32 = 0
        var h: Int32 = 0
        var sc: Float = 0
        sv_sdl_get_resolution_preview(Int32(mode), &w, &h, &sc)
        if w > 0 && h > 0 {
            return "\(w)×\(h)"
        }
        return "auto"
    }
}

private struct SVDiagnosticsTelemetryRows: View {
    @ObservedObject private var telemetry = SVTelemetryState.shared

    var body: some View {
        HStack {
            Text("Engine")
            Spacer()
            Text(telemetry.jitStatusText)
                .font(.caption.weight(.semibold))
                .foregroundColor(telemetry.isJitEnabled ? .green : .orange)
                .multilineTextAlignment(.trailing)
        }
        if telemetry.liveFps > 0 {
            HStack {
                Text("Live frame rate")
                Spacer()
                Text("\(telemetry.liveFps) FPS (about \(telemetry.liveFrameMs) ms/frame · target \(telemetry.effectiveTargetFps) · screen \(telemetry.maxDisplayFps) Hz)")
                    .font(.caption)
                    .foregroundColor(telemetry.liveFps >= 38 ? .green : (telemetry.liveFps >= 25 ? .orange : .red))
                    .monospacedDigit()
            }
        }
        HStack {
            Text("Temperature")
            Spacer()
            Text(Self.thermalLabel(for: telemetry.thermalState))
                .font(.caption.weight(.semibold))
                .foregroundColor(Self.thermalColor(for: telemetry.thermalState))
        }
    }

    private static func thermalLabel(for state: Int) -> String {
        switch state {
        case 0: return "Cool"
        case 1: return "Slightly warm"
        case 2: return "Hot (try a lower frame rate)"
        default: return "Too hot (slowing down to protect the phone)"
        }
    }

    private static func thermalColor(for state: Int) -> Color {
        switch state {
        case 0: return .green
        case 1: return .secondary
        case 2: return .orange
        default: return .red
        }
    }
}

private struct SVDiagnosticsResolutionRow: View {
    @ObservedObject private var telemetry = SVTelemetryState.shared

    var body: some View {
        if !telemetry.liveResolutionText.isEmpty {
            HStack {
                Text("Current resolution")
                Spacer()
                Text(telemetry.liveResolutionText)
                    .font(.caption.weight(.semibold))
                    .foregroundColor(.secondary)
                    .monospacedDigit()
            }
        }
    }
}

private struct SVDiagnosticsMemoryRows: View {
    @ObservedObject private var telemetry = SVTelemetryState.shared

    var body: some View {
        if !telemetry.liveMemoryFullText.isEmpty {
            VStack(alignment: .leading, spacing: 6) {
                HStack {
                    Text("Memory in use")
                    Spacer()
                    Text(telemetry.liveMemoryFullText)
                        .font(.caption)
                        .foregroundColor(telemetry.liveMemoryRatio >= 0.85 ? .red : .secondary)
                        .monospacedDigit()
                }
                ProgressView(value: telemetry.liveMemoryRatio)
                    .tint(telemetry.liveMemoryRatio >= 0.85 ? .red : (telemetry.liveMemoryRatio >= 0.72 ? .orange : .green))
            }
        }
        if !telemetry.liveVramText.isEmpty {
            HStack {
                Text("Graphics memory")
                Spacer()
                Text(telemetry.liveVramText)
                    .font(.caption)
                    .foregroundColor(.secondary)
                    .monospacedDigit()
            }
        }
    }
}

private struct SVFlagToggleRow: View {
    let title: String
    let flagURL: URL
    @State private var enabled = false

    var body: some View {
        Toggle(title, isOn: $enabled)
            .onAppear { enabled = FileManager.default.fileExists(atPath: flagURL.path) }
            .onChange(of: enabled) { newValue in
                if newValue {
                    FileManager.default.createFile(atPath: flagURL.path, contents: Data())
                } else {
                    try? FileManager.default.removeItem(at: flagURL)
                }
            }
    }
}

private struct SVLogViewerView: View {
    let store: SVModStore
    @State private var selectedLog = 0
    @State private var logText = ""
    /// Show the logs from the run before this one, e.g. the run that crashed.
    @State private var lastTime = false

    private var logFiles: [(String, URL)] {
        let suffix = lastTime ? "-last-time" : ""
        return [
            ("SMAPI", store.docsURL.appendingPathComponent("StardewValley/ErrorLogs/SMAPI\(lastTime ? "-last-time" : "-latest").txt")),
            ("console", store.dotnetURL.appendingPathComponent("console\(suffix).log")),
            ("bridge", store.dotnetURL.appendingPathComponent("bridge\(suffix).log")),
            ("Compatibility", store.reportURL),
        ]
    }

    var body: some View {
        VStack(spacing: 8) {
            Picker("Logs", selection: $selectedLog) {
                ForEach(0..<logFiles.count, id: \.self) { idx in
                    Text(logFiles[idx].0).tag(idx)
                }
            }
            .pickerStyle(.segmented)
            .padding(.horizontal)

            Toggle("From the last time the game ran (use after a crash)", isOn: $lastTime)
                .font(.caption)
                .padding(.horizontal)

            ScrollView {
                Text(logText.isEmpty ? "(This log file is empty)" : logText)
                    .font(.system(size: 11, design: .monospaced))
                    .frame(maxWidth: .infinity, alignment: .leading)
                    .padding(10)
                    .textSelection(.enabled)
            }
        }
        .navigationTitle("Logs")
        .toolbar {
            ToolbarItem(placement: .navigationBarTrailing) {
                Button("Copy") { UIPasteboard.general.string = logText }
            }
        }
        .onAppear { loadSelected() }
        .onChange(of: selectedLog) { _ in loadSelected() }
        .onChange(of: lastTime) { _ in loadSelected() }
    }

    private func loadSelected() {
        let url = logFiles[selectedLog].1
        if let text = try? String(contentsOf: url, encoding: .utf8) {
            logText = text.count > 24000 ? String(text.suffix(24000)) : text
        } else {
            logText = ""
        }
    }
}

// ---- Built-in NexusMods Browser + LCModHub-Identical Multi-Stream Interceptor ---

struct SVNexusBrowserTab: View {
    @ObservedObject var store: SVModStore
    @State private var searchText = ""
    @State private var currentURL = URL(string: "https://www.nexusmods.com/games/stardewvalley/mods")!
    @State private var downloadStatus: String?
    @State private var activeDownloadRequest: SVDownloadRequest?
    @State private var activeDownloadTitle: String = "Built-in downloader"
    @State private var fallbackTriggerNonce: Int = 0
    @State private var fallbackURL: URL?

    var body: some View {
        VStack(spacing: 6) {
            HStack(spacing: 8) {
                TextField("Search Nexus Stardew mods (name or mod ID)", text: $searchText)
                    .textFieldStyle(.roundedBorder)
                    .submitLabel(.search)
                    .onSubmit { triggerSearch() }
                Button("Search") { triggerSearch() }
                    .buttonStyle(.borderedProminent)
                    .tint(.teal)
            }
            .padding(.horizontal, 12)
            .padding(.top, 4)

            Text("⚡ LCModHub-style downloading on, \(store.downloaderConnections) parts: tapping Slow Download hands the link to the built-in downloader (resumes + unzips ZIP/RAR/7Z)")
                .font(.caption2)
                .foregroundColor(.primary)
                .padding(.horizontal, 12)
                .padding(.vertical, 5)
                .frame(maxWidth: .infinity, alignment: .leading)
                .background(Color.teal.opacity(0.14))

            if let dl = downloadStatus {
                Text(dl)
                    .font(.caption)
                    .foregroundColor(.white)
                    .padding(.horizontal, 10)
                    .padding(.vertical, 5)
                    .frame(maxWidth: .infinity)
                    .background(Color.teal.opacity(0.9))
            }

            SVNexusWebViewPublic(
                url: $currentURL,
                maxConnections: store.downloaderConnections,
                fallbackURL: $fallbackURL,
                fallbackTriggerNonce: $fallbackTriggerNonce,
                onInterceptDirectDownload: { req, title in
                    activeDownloadTitle = title
                    activeDownloadRequest = req
                },
                onDownloadedFallbackFile: { fileURL in
                    downloadStatus = "Installing \(fileURL.lastPathComponent)..."
                    store.installArchive(at: fileURL, removeSourceAfter: true) { _, msg in
                        downloadStatus = msg
                    }
                },
                onProgress: { msg in
                    downloadStatus = msg
                }
            )
        }
        .sheet(isPresented: Binding(
            get: { activeDownloadRequest != nil },
            set: { if !$0 { activeDownloadRequest = nil } }
        )) {
            if let req = activeDownloadRequest {
                SVMultiStreamDownloadSheet(
                    request: req,
                    modTitle: activeDownloadTitle,
                    store: store,
                    nexusModId: SVWorkshopClient.extractModId(from: currentURL.absoluteString) ?? 0,
                    modMeta: nil,
                    onFinished: { msg in
                        downloadStatus = msg
                        activeDownloadRequest = nil
                    },
                    onRequestWebFallback: { fbURL in
                        activeDownloadRequest = nil
                        fallbackURL = fbURL
                        fallbackTriggerNonce += 1
                    }
                )
            }
        }
    }

    private func triggerSearch() {
        let q = searchText.trimmingCharacters(in: .whitespacesAndNewlines)
        if q.isEmpty {
            currentURL = URL(string: "https://www.nexusmods.com/games/stardewvalley/mods")!
        } else if Int(q) != nil {
            currentURL = URL(string: "https://www.nexusmods.com/stardewvalley/mods/\(q)")!
        } else if let enc = q.addingPercentEncoding(withAllowedCharacters: .urlQueryAllowed),
                  let u = URL(string: "https://www.nexusmods.com/games/stardewvalley/mods?keyword=\(enc)") {
            currentURL = u
        }
    }
}

struct SVNexusWebViewPublic: UIViewRepresentable {
    @Binding var url: URL
    var maxConnections: Int
    @Binding var fallbackURL: URL?
    @Binding var fallbackTriggerNonce: Int
    var onInterceptDirectDownload: (SVDownloadRequest, String) -> Void
    var onDownloadedFallbackFile: (URL) -> Void
    var onProgress: (String) -> Void

    func makeCoordinator() -> Coordinator { Coordinator(parent: self) }

    func makeUIView(context: Context) -> WKWebView {
        let cfg = WKWebViewConfiguration()
        cfg.websiteDataStore = .default()
        cfg.allowsInlineMediaPlayback = true
        let wv = WKWebView(frame: .zero, configuration: cfg)
        wv.navigationDelegate = context.coordinator
        wv.uiDelegate = context.coordinator
        wv.allowsBackForwardNavigationGestures = true
        context.coordinator.webView = wv
        wv.evaluateJavaScript("navigator.userAgent") { res, _ in
            if let ua = res as? String, !ua.isEmpty {
                context.coordinator.cachedUserAgent = ua
            }
        }
        wv.load(URLRequest(url: url))
        return wv
    }

    func updateUIView(_ uiView: WKWebView, context: Context) {
        context.coordinator.parent = self
        if context.coordinator.lastFallbackNonce != fallbackTriggerNonce, let fb = fallbackURL {
            context.coordinator.lastFallbackNonce = fallbackTriggerNonce
            context.coordinator.forceWebKitDownloadOnce = true
            uiView.load(URLRequest(url: fb))
            return
        }
        if context.coordinator.lastRequestedInitialURL != url.absoluteString {
            context.coordinator.lastRequestedInitialURL = url.absoluteString
            if uiView.url?.absoluteString != url.absoluteString {
                uiView.load(URLRequest(url: url))
            }
        }
    }

    final class Coordinator: NSObject, WKNavigationDelegate, WKUIDelegate, WKDownloadDelegate {
        var parent: SVNexusWebViewPublic
        weak var webView: WKWebView?
        var cachedUserAgent: String?
        var forceWebKitDownloadOnce = false
        var lastFallbackNonce = 0
        var lastRequestedInitialURL: String
        private var handoffInProgress = false
        private var destURL: URL?

        init(parent: SVNexusWebViewPublic) {
            self.parent = parent
            self.lastRequestedInitialURL = parent.url.absoluteString
        }

        private func isDirectDownloadURL(_ url: URL?) -> Bool {
            guard let url else { return false }
            let scheme = (url.scheme ?? "").lowercased()
            guard scheme == "http" || scheme == "https" else { return false }

            let ext = url.pathExtension.lowercased()
            let exts: Set<String> = ["zip", "rar", "7z", "tar", "gz", "tgz", "xz", "txz"]
            if exts.contains(ext) { return true }

            let host = (url.host ?? "").lowercased()
            let cdnHosts = [
                "cf-files.nexusmods.com",
                "supporter-files.nexusmods.com",
                "files.nexusmods.com",
                "files.gamebanana.com",
                "objects.githubusercontent.com",
                "release-assets.githubusercontent.com",
                "gcdn.thunderstore.io",
                "cdn.modrinth.com",
            ]
            for cdn in cdnHosts {
                if host == cdn || host.hasSuffix("." + cdn) {
                    return true
                }
            }
            return false
        }

        private func handoffToMultiStream(url: URL, suggestedName: String?, referer: String?) {
            guard !handoffInProgress else { return }
            handoffInProgress = true

            let targetHost = (url.host ?? "").lowercased()
            let isHTTPS = (url.scheme ?? "").lowercased() == "https"
            let store = webView?.configuration.websiteDataStore.httpCookieStore ?? WKWebsiteDataStore.default().httpCookieStore

            store.getAllCookies { [weak self] cookies in
                guard let self else { return }
                let now = Date()
                var pairs: [String] = []
                for c in cookies {
                    if let exp = c.expiresDate, exp < now { continue }
                    if c.isSecure && !isHTTPS { continue }
                    var dom = c.domain.lowercased()
                    if dom.hasPrefix(".") { dom.removeFirst() }
                    if targetHost == dom || targetHost.hasSuffix("." + dom) {
                        pairs.append("\(c.name)=\(c.value)")
                    }
                }

                DispatchQueue.main.async {
                    let req = SVDownloadRequest()
                    req.url = url
                    req.suggestedFileName = (suggestedName?.isEmpty == false) ? suggestedName : url.lastPathComponent
                    req.cookieHeader = pairs.isEmpty ? nil : pairs.joined(separator: "; ")
                    req.referer = (referer?.isEmpty == false) ? referer : self.parent.url.absoluteString
                    req.userAgent = self.cachedUserAgent
                    req.maxConnections = UInt(max(1, min(8, self.parent.maxConnections)))
                    let title = (suggestedName?.isEmpty == false ? suggestedName! : (url.lastPathComponent.isEmpty ? "Mod download" : url.lastPathComponent))
                    self.parent.onInterceptDirectDownload(req, title)
                    DispatchQueue.main.asyncAfter(deadline: .now() + 0.6) {
                        self.handoffInProgress = false
                    }
                }
            }
        }

        // Keep target="_blank" inside WebView
        func webView(_ webView: WKWebView,
                     createWebViewWith configuration: WKWebViewConfiguration,
                     for navigationAction: WKNavigationAction,
                     windowFeatures: WKWindowFeatures) -> WKWebView? {
            if navigationAction.targetFrame?.isMainFrame != true, let reqURL = navigationAction.request.url {
                webView.load(URLRequest(url: reqURL))
            }
            return nil
        }

        func webView(_ webView: WKWebView, didFinish navigation: WKNavigation!) {
            if cachedUserAgent == nil {
                webView.evaluateJavaScript("navigator.userAgent") { [weak self] res, _ in
                    if let ua = res as? String, !ua.isEmpty {
                        self?.cachedUserAgent = ua
                    }
                }
            }
        }

        func webView(_ webView: WKWebView,
                     decidePolicyFor navigationAction: WKNavigationAction,
                     decisionHandler: @escaping (WKNavigationActionPolicy) -> Void) {
            let reqURL = navigationAction.request.url
            let method = (navigationAction.request.httpMethod ?? "GET").uppercased()
            let looksLikeDownload = navigationAction.shouldPerformDownload || isDirectDownloadURL(reqURL)
            if looksLikeDownload {
                if !forceWebKitDownloadOnce, method == "GET", let u = reqURL {
                    decisionHandler(.cancel)
                    handoffToMultiStream(url: u, suggestedName: u.lastPathComponent, referer: webView.url?.absoluteString)
                    return
                }
                decisionHandler(.download)
                return
            }
            decisionHandler(.allow)
        }

        func webView(_ webView: WKWebView,
                     decidePolicyFor navigationResponse: WKNavigationResponse,
                     decisionHandler: @escaping (WKNavigationResponsePolicy) -> Void) {
            var isAttachment = false
            var dispName: String? = nil
            if let http = navigationResponse.response as? HTTPURLResponse {
                for (k, v) in http.allHeaderFields {
                    if String(describing: k).lowercased() == "content-disposition" {
                        let vs = String(describing: v)
                        if vs.lowercased().contains("attachment") { isAttachment = true }
                        dispName = SVDownloader.parseFilename(fromContentDisposition: vs)
                        break
                    }
                }
            }

            if !navigationResponse.canShowMIMEType || isAttachment {
                if !forceWebKitDownloadOnce, let respURL = navigationResponse.response.url {
                    decisionHandler(.cancel)
                    let sugg = dispName ?? navigationResponse.response.suggestedFilename
                    handoffToMultiStream(url: respURL, suggestedName: sugg, referer: webView.url?.absoluteString)
                    return
                }
                decisionHandler(.download)
                return
            }
            decisionHandler(.allow)
        }

        func webView(_ webView: WKWebView, navigationAction: WKNavigationAction, didBecome download: WKDownload) {
            forceWebKitDownloadOnce = false
            download.delegate = self
            DispatchQueue.main.async { self.parent.onProgress("Downloading through the browser…") }
        }

        func webView(_ webView: WKWebView, navigationResponse: WKNavigationResponse, didBecome download: WKDownload) {
            forceWebKitDownloadOnce = false
            download.delegate = self
            DispatchQueue.main.async { self.parent.onProgress("Downloading through the browser…") }
        }

        func download(_ download: WKDownload, decideDestinationUsing response: URLResponse,
                      suggestedFilename: String, completionHandler: @escaping (URL?) -> Void) {
            let tmp = SVDownloader.downloadsDirectoryURL().appendingPathComponent(suggestedFilename)
            try? FileManager.default.removeItem(at: tmp)
            destURL = tmp
            completionHandler(tmp)
        }

        func downloadDidFinish(_ download: WKDownload) {
            if let file = destURL {
                DispatchQueue.main.async { self.parent.onDownloadedFallbackFile(file) }
            }
        }

        func download(_ download: WKDownload, didFailWithError error: Error, resumeData: Data?) {
            DispatchQueue.main.async {
                self.parent.onProgress("Download failed: \(error.localizedDescription)")
            }
        }
    }
}

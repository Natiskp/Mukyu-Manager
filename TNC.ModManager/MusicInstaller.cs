using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace TNC.ModManager
{
    /// <summary>
    /// Uma faixa de música que um mod quer substituir. Folder é "bgm2" (música antiga)
    /// ou "bgm" (música nova), as duas pastas dentro de data\ do jogo.
    /// </summary>
    public sealed record MusicTrack(string Folder, string FileName, string SourcePath);

    /// <summary>Um arquivo de loop (th06_NN.pos ou th06_NNo.pos) trazido por um mod.</summary>
    public sealed record LoopOverride(string PosName, string SourcePath);

    /// <summary>O que o manager encontrou de instalável dentro de um mod.</summary>
    public sealed class MusicModContent
    {
        public List<MusicTrack> Tracks { get; } = new();

        public List<LoopOverride> Loops { get; } = new();

        public Dictionary<TextureEntry,string> Textures { get; } = new();

        public List<TextChange> TextChanges { get; } = new();
        public List<DialogueEdit> DialogueEdits { get; } = new();
        public List<AttackChange> AttackChanges { get; } = new();
        public Dictionary<TextureEntry,string> Effects { get; } = new();

        public bool IsEmpty => AttackChanges.Count == 0 && DialogueEdits.Count == 0 && Effects.Count == 0 && TextChanges.Count == 0 && Textures.Count == 0 && Tracks.Count == 0 && Loops.Count == 0;
    }

    /// <summary>
    /// Procura, dentro de um mod importado, faixas th06_NN.opus e loops th06_NN(o).pos.
    /// A pasta em que a faixa está decide o destino: "bgm" vai para a música nova e
    /// "bgm2" para a antiga. Faixas fora dessas pastas são tratadas como música antiga.
    /// </summary>
    public static class MusicModScanner
    {
        public const string OldMusicFolder = "bgm2";
        public const string NewMusicFolder = "bgm";

        private static readonly Regex TrackName = new(
            @"^th06_\d{2}\.opus$",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        private static readonly Regex PosName = new(
            @"^th06_(0[1-9]|1[0-8])o?\.pos$",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        public static bool IsTrackFileName(string name) => TrackName.IsMatch(name);

        public static bool IsPosFileName(string name) => PosName.IsMatch(name);

        public static MusicModContent Scan(string modFolder)
        {

            var content = new MusicModContent();
            // Chave -> (item, estava numa pasta com o nome exato bgm/bgm2).
            var tracks = new Dictionary<string, (MusicTrack Track, bool Exact)>(
                StringComparer.OrdinalIgnoreCase);

            var loops = new Dictionary<string, LoopOverride>(StringComparer.OrdinalIgnoreCase);

            foreach (string file in Directory.EnumerateFiles(
                modFolder, "*", SearchOption.AllDirectories))
            {
                string name = Path.GetFileName(file);
                string parent = Path.GetFileName(Path.GetDirectoryName(file)) ?? "";

                if (name.Equals(GameText.PatchName, StringComparison.OrdinalIgnoreCase))
                    content.TextChanges.AddRange(GameText.ReadPatch(file));
                else if (name.Equals(DialogueScript.PatchName, StringComparison.OrdinalIgnoreCase))
                    content.DialogueEdits.AddRange(DialogueScript.ReadPatch(file));
                else if (name.Equals(AttackPatch.PatchName, StringComparison.OrdinalIgnoreCase))
                    content.AttackChanges.AddRange(AttackPatch.Read(file));
                else if (name.EndsWith(".dds", StringComparison.OrdinalIgnoreCase))
                {
                    var archive = TextureCatalog.Archives.FirstOrDefault(a => a.Equals(parent, StringComparison.OrdinalIgnoreCase));
                    if (archive != null && !content.Textures.TryAdd(new TextureEntry(archive, name), file))
                        throw new InvalidDataException(name);
                }
                else if (SoundEffectCatalog.IsEffect(new TextureEntry(parent, name)))
                {
                    if (!content.Effects.TryAdd(new TextureEntry(SoundEffectCatalog.Archive, name), file))
                        throw new InvalidDataException(name);
                }
                else if (IsTrackFileName(name))
                {
                    string folder;
                    bool exact;

                    if (parent.Equals(NewMusicFolder, StringComparison.OrdinalIgnoreCase))
                    {
                        folder = NewMusicFolder;
                        exact = true;
                    }
                    else if (parent.Equals(OldMusicFolder, StringComparison.OrdinalIgnoreCase))
                    {
                        folder = OldMusicFolder;
                        exact = true;
                    }
                    else
                    {
                        folder = OldMusicFolder;
                        exact = false;
                    }

                    string fileName = name.ToLowerInvariant();
                    string key = folder + "/" + fileName;

                    if (!tracks.TryGetValue(key, out var existing) ||
                        (exact && !existing.Exact))
                    {
                        tracks[key] = (new MusicTrack(folder, fileName, file), exact);
                    }
                }
                else if (IsPosFileName(name))
                {
                    string key = name.ToLowerInvariant();
                    loops.TryAdd(key, new LoopOverride(key, file));
                }
            }



            foreach (var pair in tracks.OrderBy(p => p.Key, StringComparer.OrdinalIgnoreCase))
                content.Tracks.Add(pair.Value.Track);

            foreach (var pair in loops.OrderBy(p => p.Key, StringComparer.OrdinalIgnoreCase))
                content.Loops.Add(pair.Value);

            AttackPatch.Validate(content.AttackChanges);
            return content;
        }
    }

    /// <summary>Registro de uma faixa que o manager substituiu no jogo.</summary>
    public sealed class InstalledTrack
    {
        /// <summary>"bgm" ou "bgm2". Registros antigos, sem este campo, eram sempre bgm2.</summary>
        public string Folder { get; set; } = "bgm2";

        public string FileName { get; set; } = "";

        /// <summary>Pasta (em ImportedMods) do mod que está instalado nesta faixa.</summary>
        public string ModFolder { get; set; } = "";

        /// <summary>SHA-256 do arquivo original do jogo, guardado no backup.</summary>
        public string OriginalSha256 { get; set; } = "";

        /// <summary>SHA-256 do arquivo do mod que está no jogo agora.</summary>
        public string InstalledSha256 { get; set; } = "";

        /// <summary>
        /// Preenchido antes de copiar e limpo depois. Se o programa for interrompido
        /// no meio, permite reconhecer o arquivo como "nosso" na próxima vez.
        /// </summary>
        public string PendingSha256 { get; set; } = "";
    }

    /// <summary>Registro da alteração feita em data\th06MD.dat (loops).</summary>
    public sealed class MdRecord
    {
        public string OriginalSha256 { get; set; } = "";

        public string InstalledSha256 { get; set; } = "";

        public string PendingSha256 { get; set; } = "";
    }

    public sealed class TextureArchiveRecord
    {
        public string OriginalSha256 { get; set; } = "";
        public string InstalledSha256 { get; set; } = "";
        public string PendingSha256 { get; set; } = "";
        public Dictionary<string, string>? AppliedTextures { get; set; }
    }

    public sealed class InstallState
    {
        public List<InstalledTrack> Tracks { get; set; } = new();

        public Dictionary<string, TextureArchiveRecord> Textures { get; set; } = new();

        public MdRecord? Md { get; set; }
    }

    public sealed class InstallResult
    {
        public int TextureCount { get; set; }
        public int EffectsApplied { get; set; }
        public int TextChangesApplied { get; set; }
        public int DialogueEditsApplied { get; set; }
        public int AttackChangesApplied { get; set; }
        public int ArchivesRestored { get; set; }
        public int Installed { get; set; }

        public int Restored { get; set; }

        public int LoopsApplied { get; set; }

        public int LoopsRestored { get; set; }

        public List<string> Messages { get; } = new();
    }

    /// <summary>Funções de arquivo compartilhadas.</summary>
    internal static class FileUtil
    {
        private static readonly JsonSerializerOptions JsonOptions = new()
        {
            WriteIndented = true
        };

        public static string HashFile(string path)
        {
            using FileStream stream = File.OpenRead(path);
            return Convert.ToHexString(SHA256.HashData(stream));
        }

        public static void CopyAtomic(string source, string destination)
        {
            string temp = destination + ".mukyu-tmp";

            try
            {
                File.Copy(source, temp, overwrite: true);
                File.Move(temp, destination, overwrite: true);
            }
            finally
            {
                if (File.Exists(temp))
                {
                    try { File.Delete(temp); } catch { }
                }
            }
        }

        public static void WriteAtomic(string destination, byte[] bytes)
        {
            string temp = destination + ".mukyu-tmp";

            try
            {
                File.WriteAllBytes(temp, bytes);
                File.Move(temp, destination, overwrite: true);
            }
            finally
            {
                if (File.Exists(temp))
                {
                    try { File.Delete(temp); } catch { }
                }
            }
        }

        public static void WriteJsonAtomic<T>(string path, T value)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);

            string temp = path + ".tmp";

            File.WriteAllText(temp, JsonSerializer.Serialize(value, JsonOptions));
            File.Move(temp, path, overwrite: true);
        }
    }

    /// <summary>Grava JSON sem deixar o arquivo pela metade se algo falhar.</summary>
    internal static class JsonFile
    {
        public static void WriteAtomic<T>(string path, T value) =>
            FileUtil.WriteJsonAtomic(path, value);
    }

    /// <summary>
    /// Aplica a seleção de mods de música no jogo: troca faixas em data\bgm e data\bgm2
    /// (guardando o original de cada uma em %AppData%\MukyuManager\Backups) e ajusta os
    /// loops em data\th06MD.dat. Ao desmarcar um mod, restaura o que ele trocou.
    /// </summary>
    public sealed class MusicInstaller
    {
        private enum FileClass
        {
            Ours,       // é o arquivo que o manager instalou
            Original,   // é o arquivo original do jogo
            External    // outra coisa (por exemplo, o jogo foi atualizado)
        }

        private const long MaxTrackBytes = 200L * 1024 * 1024;

        private readonly string dataDir;
        private readonly string backupRoot;
        private readonly string stateFile;
        private readonly string modsRoot;
        private readonly LoopPatcher loopPatcher;

        public MusicInstaller(string gamePath, string appDataFolder, string modsFolder)
        {
            dataDir = Path.Combine(gamePath, "data");
            backupRoot = Path.Combine(appDataFolder, "Backups");
            stateFile = Path.Combine(appDataFolder, "install-state.json");

            modsRoot = Path.GetFullPath(modsFolder)
                .TrimEnd(Path.DirectorySeparatorChar)
                + Path.DirectorySeparatorChar;

            loopPatcher = new LoopPatcher(dataDir, backupRoot);
        }

        /// <summary>
        /// Deixa o jogo com exatamente os mods de música em selectedMods.
        /// Lança exceção, antes de mexer em qualquer arquivo, se algo estiver errado.
        /// </summary>
        public InstallResult Apply(IReadOnlyCollection<string> selectedMods, bool requireRestoration = false)
        {
            if (Process.GetProcessesByName("th06nc").Length > 0)
                throw new InvalidOperationException(
                    Loc.T("O jogo está aberto. Feche o Touhou New Classic antes de salvar."));

            if (!Directory.Exists(dataDir))
                throw new InvalidOperationException(
                    Loc.T("A pasta data não foi encontrada na pasta do jogo:\n") + dataDir);

            var result = new InstallResult();
            InstallState state = LoadState();

            // 1. O que deve ficar instalado.
            var desired = new Dictionary<string, (string Mod, MusicTrack Track)>(
                StringComparer.OrdinalIgnoreCase);

            var textures = new Dictionary<TextureEntry,string>();
            var textChanges = new Dictionary<(string Key, string Language), TextChange>();
            var dialogueEdits = new List<DialogueEdit>();
            var attackChanges = new List<AttackChange>();
            var dialogueScenes = new HashSet<(int, string, int)>();
            var desiredLoops = new Dictionary<string, (string Mod, string Source)>(
                StringComparer.OrdinalIgnoreCase);

            foreach (string mod in selectedMods)
            {
                string modPath = ResolveModPath(mod);
                MusicModContent content = MusicModScanner.Scan(modPath);

                foreach (var scene in content.DialogueEdits.Select(e => (e.Stage, e.Route, e.Scene)).Distinct())
                    if (!dialogueScenes.Add(scene)) throw new InvalidOperationException(Loc.T("Conflito de cena de diálogo."));
                dialogueEdits.AddRange(content.DialogueEdits);
                attackChanges.AddRange(content.AttackChanges);

                foreach (var change in content.TextChanges)
                    if (!textChanges.TryAdd((change.Key, change.Language), change))
                        throw new InvalidOperationException(Loc.T("Conflito de texto. ") + change.Key + " / " + change.Language);

                foreach (var (entry, file) in content.Textures.Concat(content.Effects))
                    if (!textures.TryAdd(entry, file))
                        throw new InvalidOperationException(Loc.T(SoundEffectCatalog.IsEffect(entry) ? "Conflito de efeito sonoro. " : "Conflito de textura. ") + entry);

                foreach (MusicTrack track in content.Tracks)
                {
                    string key = TrackKey(track.Folder, track.FileName);

                    if (desired.TryGetValue(key, out var other))
                        throw new InvalidOperationException(
                            Loc.F("Conflito: os mods \"{0}\" e \"{1}\" substituem a mesma ", other.Mod, mod) +
                            Loc.F("faixa ({0}\\{1}). Desmarque um deles.", track.Folder, track.FileName));

                    desired[key] = (mod, track);
                }

                foreach (LoopOverride loop in content.Loops)
                {
                    if (desiredLoops.TryGetValue(loop.PosName, out var otherLoop))
                        throw new InvalidOperationException(
                            Loc.F("Conflito: os mods \"{0}\" e \"{1}\" trazem o mesmo ", otherLoop.Mod, mod) +
                            Loc.F("arquivo de loop ({0}). Desmarque um deles.", loop.PosName));

                    desiredLoops[loop.PosName] = (mod, loop.SourcePath);
                }
            }

            // 2. Valida tudo antes de tocar em qualquer arquivo do jogo.
            foreach (var pair in desired)
            {
                MusicTrack track = pair.Value.Track;

                if (!File.Exists(TargetPath(track.Folder, track.FileName)))
                    throw new InvalidOperationException(
                        Loc.F("A faixa {0}\\{1} não existe no jogo. ", track.Folder, track.FileName) +
                        Loc.T("O manager só substitui faixas que já existem."));

                ValidateTrackFile(track.SourcePath);
            }

            var loops = new Dictionary<string, (uint Start, uint End)>(
                StringComparer.OrdinalIgnoreCase);

            foreach (var pair in desiredLoops)
            {
                if (!LoopPatcher.IsKnownPos(pair.Key))
                    throw new InvalidOperationException(
                        Loc.F("{0}: arquivo de loop desconhecido (use th06_01.pos a th06_18o.pos).", pair.Key));

                loops[pair.Key] = LoopPatcher.ReadLoopFile(pair.Value.Source);
            }

            byte[]? mdBase = loopPatcher.PrepareBase(loops, state);
            using var installer = new TextureInstaller(dataDir, backupRoot, state, () => SaveState(state));
            DialogueScript.Validate(dialogueEdits);
            AttackPatch.Validate(attackChanges);
            installer.Prepare(textures, textChanges.Values, dialogueEdits, attackChanges);
            result.AttackChangesApplied = installer.AttackChangesApplied;
            result.TextChangesApplied = installer.TextChangesApplied;
            result.DialogueEditsApplied = installer.DialogueEditsApplied;
            result.TextureCount = installer.TexturesApplied;
            result.EffectsApplied = installer.EffectsApplied;
            result.ArchivesRestored = state.Textures.Keys.Except(textures.Keys.Select(t => t.Archive)
                .Concat(textChanges.Count > 0 || dialogueEdits.Any(e => e.IsBox) ? new[] { GameText.Entry.Archive } : Array.Empty<string>())
                .Concat(dialogueEdits.Count > 0 || attackChanges.Count > 0 ? new[] { "th06ST.dat" } : Array.Empty<string>())).Count();

            // 3. Restaura as faixas que estavam instaladas e não são mais desejadas.
            foreach (InstalledTrack installed in state.Tracks.ToList())
            {
                if (desired.ContainsKey(TrackKey(installed.Folder, installed.FileName)))
                    continue;

                RestoreTrack(installed, result, requireRestoration);

                state.Tracks.Remove(installed);
                SaveState(state);
            }

            // 4. Instala (ou atualiza) as faixas desejadas.
            foreach (var pair in desired)
            {
                string mod = pair.Value.Mod;
                MusicTrack track = pair.Value.Track;

                string folder = track.Folder;
                string name = track.FileName;
                string target = TargetPath(folder, name);

                string sourceHash = FileUtil.HashFile(track.SourcePath);
                string currentHash = FileUtil.HashFile(target);

                InstalledTrack? rec = state.Tracks.FirstOrDefault(t =>
                    string.Equals(t.Folder, folder, StringComparison.OrdinalIgnoreCase) &&
                    string.Equals(t.FileName, name, StringComparison.OrdinalIgnoreCase));

                if (rec == null)
                {
                    // Primeira vez nesta faixa: guarda o original antes de trocar.
                    MakeBackup(target, folder, name, currentHash);

                    rec = new InstalledTrack
                    {
                        Folder = folder,
                        FileName = name,
                        OriginalSha256 = currentHash
                    };

                    state.Tracks.Add(rec);
                }
                else
                {
                    FileClass kind = Classify(rec, currentHash);

                    if (kind == FileClass.Ours &&
                        rec.ModFolder == mod &&
                        rec.InstalledSha256 == sourceHash)
                    {
                        continue; // já está instalado exatamente assim
                    }

                    if (kind == FileClass.External)
                    {
                        result.Messages.Add(
                            Loc.F("{0}\\{1}: o arquivo do jogo mudou desde a última ", folder, name) +
                            Loc.T("instalação (talvez por uma atualização). A versão atual passou ") +
                            Loc.T("a ser o original."));

                        rec.OriginalSha256 = currentHash;
                        MakeBackup(target, folder, name, currentHash);
                    }
                    else if (kind == FileClass.Original && !File.Exists(BackupPath(folder, name)))
                    {
                        MakeBackup(target, folder, name, currentHash);
                    }
                }

                // Registra a intenção antes de copiar, para se recuperar de uma interrupção.
                rec.ModFolder = mod;
                rec.PendingSha256 = sourceHash;
                SaveState(state);

                FileUtil.CopyAtomic(track.SourcePath, target);

                if (FileUtil.HashFile(target) != sourceHash)
                    throw new IOException(
                        Loc.F("Não foi possível conferir {0}\\{1} depois de copiar.", folder, name));

                rec.InstalledSha256 = sourceHash;
                rec.PendingSha256 = "";
                SaveState(state);

                result.Installed++;
            }

            // 5. Loops da música (data\th06MD.dat).
            loopPatcher.Apply(loops, mdBase, state, result, () => SaveState(state), requireRestoration);
            installer.Apply();

            return result;
        }

        // -------------------------
        // RESTORE
        // -------------------------

        private void RestoreTrack(InstalledTrack track, InstallResult result, bool requireRestoration)
        {
            string folder = track.Folder;
            string name = track.FileName;
            string label = $"{folder}\\{name}";

            string target = TargetPath(folder, name);
            string backup = BackupPath(folder, name);

            if (!File.Exists(target))
            {
                result.Messages.Add(Loc.F("{0}: o arquivo não existe mais no jogo; registro descartado.", label));
            }
            else
            {
                FileClass kind = Classify(track, FileUtil.HashFile(target));

                if (kind == FileClass.Ours)
                {
                    if (!File.Exists(backup))
                    {
                        if (requireRestoration) throw new IOException(Loc.T("Backup inválido. ") + backup);
                        result.Messages.Add(
                            Loc.F("{0}: o backup não foi encontrado. Use \"Verificar integridade ", label) +
                            Loc.T("dos arquivos locais\" na Steam para recuperar o original."));
                    }
                    else if (FileUtil.HashFile(backup) != track.OriginalSha256)
                    {
                        if (requireRestoration) throw new IOException(Loc.T("Backup inválido. ") + backup);
                        result.Messages.Add(
                            Loc.F("{0}: o backup está corrompido e não foi usado. Use \"Verificar ", label) +
                            Loc.T("integridade dos arquivos locais\" na Steam para recuperar o original."));
                    }
                    else
                    {
                        FileUtil.CopyAtomic(backup, target);

                        if (FileUtil.HashFile(target) != track.OriginalSha256)
                            throw new IOException(Loc.F("Não foi possível conferir {0} depois de restaurar.", label));

                        result.Restored++;
                    }
                }
                else if (kind == FileClass.External)
                {
                    result.Messages.Add(
                        Loc.F("{0}: o arquivo foi alterado fora do Mukyu Manager (talvez por uma ", label) +
                        Loc.T("atualização do jogo). Mantive a versão atual."));
                }
                // Original: já está como o jogo o entregou, não há nada a restaurar.
            }

            try
            {
                if (File.Exists(backup))
                    File.Delete(backup);
            }
            catch
            {
                // Um backup que sobrou não atrapalha; será sobrescrito na próxima vez.
            }
        }

        // -------------------------
        // HELPERS
        // -------------------------

        private static string TrackKey(string folder, string fileName) =>
            folder.ToLowerInvariant() + "/" + fileName.ToLowerInvariant();

        private static FileClass Classify(InstalledTrack track, string currentHash)
        {
            if (currentHash == track.InstalledSha256 ||
                (track.PendingSha256.Length > 0 && currentHash == track.PendingSha256))
                return FileClass.Ours;

            if (currentHash == track.OriginalSha256)
                return FileClass.Original;

            return FileClass.External;
        }

        private string ResolveModPath(string modFolderName)
        {
            string path = Path.GetFullPath(Path.Combine(modsRoot, modFolderName));

            if (!path.StartsWith(modsRoot, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException(Loc.F("Caminho de mod inválido: {0}", modFolderName));

            if (!Directory.Exists(path))
                throw new InvalidOperationException(
                    Loc.F("O mod \"{0}\" não foi encontrado na biblioteca.", modFolderName));

            return path;
        }

        private static void CheckTrackName(string folder, string trackFileName)
        {
            bool folderOk =
                folder.Equals(MusicModScanner.OldMusicFolder, StringComparison.OrdinalIgnoreCase) ||
                folder.Equals(MusicModScanner.NewMusicFolder, StringComparison.OrdinalIgnoreCase);

            if (!folderOk || !MusicModScanner.IsTrackFileName(trackFileName))
                throw new InvalidOperationException(Loc.F("Faixa inválida: {0}\\{1}", folder, trackFileName));
        }

        private string TargetPath(string folder, string trackFileName)
        {
            CheckTrackName(folder, trackFileName);
            return Path.Combine(dataDir, folder, trackFileName);
        }

        private string BackupPath(string folder, string trackFileName)
        {
            CheckTrackName(folder, trackFileName);
            return Path.Combine(backupRoot, folder, trackFileName);
        }

        private void MakeBackup(string target, string folder, string name, string expectedHash)
        {
            string backup = BackupPath(folder, name);

            Directory.CreateDirectory(Path.GetDirectoryName(backup)!);
            FileUtil.CopyAtomic(target, backup);

            if (FileUtil.HashFile(backup) != expectedHash)
                throw new IOException(Loc.F("Não foi possível conferir o backup de {0}\\{1}.", folder, name));
        }

        // Os .opus do jogo não são Ogg Opus comuns: têm um cabeçalho próprio.
        // Observado nos originais: 0x00 = 0x80000001, 0x04 = 0x18, 0x0C = 48000 (Hz),
        // 0x20 = 0x80000004 (início do bloco de dados), 0x24 = tamanho dos dados.
        internal static void ValidateTrackFile(string path)
        {
            var info = new FileInfo(path);

            if (info.Length < 64 || info.Length > MaxTrackBytes)
                throw new InvalidDataException(
                    Loc.F("{0}: tamanho inválido (esperado entre 64 bytes e 200 MB).", info.Name));

            byte[] head = new byte[64];

            using (FileStream stream = File.OpenRead(path))
            {
                stream.ReadExactly(head);
            }

            uint headerTag = BitConverter.ToUInt32(head, 0x00);
            uint headerSize = BitConverter.ToUInt32(head, 0x04);
            uint sampleRate = BitConverter.ToUInt32(head, 0x0C);
            uint dataTag = BitConverter.ToUInt32(head, 0x20);

            if (headerTag != 0x80000001 ||
                headerSize != 0x18 ||
                sampleRate != 48000 ||
                dataTag != 0x80000004)
            {
                throw new InvalidDataException(
                    Loc.F("{0}: não está no formato de música do jogo. ", info.Name) +
                    Loc.T("Os .opus do Touhou New Classic não são arquivos Opus comuns; ") +
                    Loc.T("o mod precisa usar arquivos no mesmo formato dos originais."));
            }
        }

        private InstallState LoadState()
        {
            if (!File.Exists(stateFile))
                return new InstallState();

            try
            {
                InstallState state =
                    JsonSerializer.Deserialize<InstallState>(File.ReadAllText(stateFile))
                    ?? new InstallState();

                state.Tracks ??= new List<InstalledTrack>();

                foreach (InstalledTrack track in state.Tracks)
                {
                    track.Folder ??= "bgm2";
                    track.FileName ??= "";
                    track.ModFolder ??= "";
                    track.OriginalSha256 ??= "";
                    track.InstalledSha256 ??= "";
                    track.PendingSha256 ??= "";
                }

                if (state.Md != null)
                {
                    state.Md.OriginalSha256 ??= "";
                    state.Md.InstalledSha256 ??= "";
                    state.Md.PendingSha256 ??= "";
                }

                return state;
            }
            catch (JsonException)
            {
                throw new InvalidDataException(
                    Loc.T("O registro de instalação está corrompido:\n") + stateFile +
                    Loc.T("\n\nNada foi alterado no jogo. Use \"Verificar integridade dos arquivos ") +
                    Loc.T("locais\" na Steam e apague esse arquivo para recomeçar."));
            }
        }

        private void SaveState(InstallState state) => FileUtil.WriteJsonAtomic(stateFile, state);
    }
}





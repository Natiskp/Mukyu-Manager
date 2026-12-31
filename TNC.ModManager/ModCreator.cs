using System.IO;

namespace TNC.ModManager
{
    /// <summary>Destino da música criada: Clássico (bgm2), Novo Clássico (bgm) ou os dois.</summary>
    public enum ModMusicTarget
    {
        Old,
        New,
        Both
    }

    /// <summary>Uma faixa a ser trocada dentro de um mod.</summary>
    public sealed record ModTrackRequest(
        int TrackNumber,
        ModMusicTarget Target,
        string AudioPath,
        bool SetLoop,
        double LoopStartSeconds,
        double? LoopEndSeconds,
        bool AlreadyEncoded = false,
        string? ExistingLoopPath = null,
        double TrimStartSeconds = 0,
        double? TrimEndSeconds = null, double Gain = 1, double Bpm = 0, double BeatOffset = 0, bool SnapBeats = false);

    public sealed record ModTextureRequest(TextureEntry Entry, string SourcePath);

    public sealed record ModCreateRequest(
        string ModName,
        IReadOnlyList<ModTrackRequest> Tracks,
        string? IconPath = null,
        IReadOnlyList<ModTextureRequest>? Textures = null,
        IReadOnlyList<TextChange>? TextChanges = null,
        IReadOnlyList<LoopOverride>? ExtraLoops = null,
        string? EditFolder = null,
        IReadOnlyList<ModSoundRequest>? Effects = null,
        IReadOnlyList<DialogueEdit>? DialogueEdits = null, IReadOnlyList<AttackChange>? AttackChanges = null);

    public sealed record ModCreateResult(
        string FolderName,
        int TrackCount,
        double TotalSeconds);

    /// <summary>
    /// Converte os áudios para o formato do jogo e monta um mod de música na biblioteca,
    /// com uma ou várias faixas: bgm2\th06_NN.opus e/ou bgm\th06_NN.opus, mais os arquivos
    /// de loop (.pos), se pedidos.
    /// </summary>
    public static class ModCreator
    {
        // Os loops do th06MD.dat são medidos em amostras a 44,1 kHz.
        private const double LoopUnitsPerSecond = 44100.0;

        public static ModCreateResult Create(
            ModCreateRequest request, string modsFolder, IProgress<double>? progress = null)
        {
            string name = SanitizeName(request.ModName);

            if (name.Length == 0)
                throw new InvalidOperationException(Loc.T("Dê um nome ao mod."));

            var textures = request.Textures ?? Array.Empty<ModTextureRequest>();
            var textChanges = request.TextChanges ?? Array.Empty<TextChange>();
            var dialogues = request.DialogueEdits ?? Array.Empty<DialogueEdit>();
            DialogueScript.Validate(dialogues);
            var attacks = request.AttackChanges ?? Array.Empty<AttackChange>();
            AttackPatch.Validate(attacks);
            var effects = request.Effects ?? Array.Empty<ModSoundRequest>();
            if (effects.Any(e => !SoundEffectCatalog.IsEffect(e.Entry) || !File.Exists(e.SourcePath)) ||
                effects.Select(e => e.Entry).Distinct().Count() != effects.Count)
                throw new InvalidDataException(Loc.T("Efeito sonoro inválido."));
            var extraLoops = request.ExtraLoops ?? Array.Empty<LoopOverride>();
            if (request.Tracks.Count + textures.Count + textChanges.Count + extraLoops.Count + effects.Count + dialogues.Count + attacks.Count == 0)
                throw new InvalidOperationException(Loc.T("Adicione conteúdo ao mod."));
            var textureKeys = new HashSet<TextureEntry>();
            foreach (var texture in textures)
            {
                if (!TextureCatalog.Archives.Contains(texture.Entry.Archive) ||
                    Path.GetFileName(texture.Entry.Name) != texture.Entry.Name ||
                    !texture.Entry.Name.EndsWith(".dds", StringComparison.OrdinalIgnoreCase) ||
                    !textureKeys.Add(texture.Entry) || !File.Exists(texture.SourcePath))
                    throw new InvalidDataException(texture.Entry.ToString());
            }
            if (textChanges.Any(c => c.Value == null || c.Value.Contains('\0')) ||
                textChanges.Select(c => (c.Key, c.Language)).Distinct().Count() != textChanges.Count)
                throw new InvalidDataException(Loc.T("Texto inválido."));

            // Valida tudo antes de converter qualquer coisa.
            if (!string.IsNullOrWhiteSpace(request.IconPath))
                ModIcon.Validate(request.IconPath);

            var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (ModTrackRequest track in request.Tracks)
            {
                ValidateTrack(track);

                foreach (string folder in Folders(track.Target))
                {
                    if (!used.Add(folder + "/" + TrackName(track.TrackNumber)))
                        throw new InvalidOperationException(
                            Loc.F("A faixa {0:00} aparece duas vezes para o mesmo modo.", track.TrackNumber));
                }
            }

            string folderName = request.EditFolder ?? $"{name}_{DateTime.Now:yyyyMMdd_HHmmss}";
            if (Path.GetFileName(folderName) != folderName || folderName.StartsWith('.'))
                throw new InvalidDataException(folderName);
            string finalPath = Path.Combine(modsFolder, folderName);
            if (request.EditFolder != null && !Directory.Exists(finalPath))
                throw new DirectoryNotFoundException(finalPath);

            // Monta tudo numa pasta temporária (que começa com ponto, e a lista de mods ignora)
            // dentro da própria pasta de mods e só então a renomeia, para nunca deixar um mod
            // pela metade na lista.
            Directory.CreateDirectory(modsFolder);

            string tempPath = Path.Combine(
                modsFolder,
                ".create-" + Guid.NewGuid().ToString("N"));

            try
            {
                Directory.CreateDirectory(tempPath);

                if (request.EditFolder != null)
                    ModEditing.CopyExtras(finalPath, tempPath);
                int count = request.Tracks.Count;
                double totalSeconds = 0;

                for (int i = 0; i < count; i++)
                {
                    var scaled = new ScaledProgress(progress, i / (double)count, 1.0 / count);

                    totalSeconds += CreateTrackFiles(request.Tracks[i], tempPath, scaled);
                }

                foreach (var loop in extraLoops)
                {
                    if (!LoopPatcher.IsKnownPos(loop.PosName)) throw new InvalidDataException(loop.PosName);
                    LoopPatcher.ReadLoopFile(loop.SourcePath);
                    string destination = Path.Combine(tempPath, loop.PosName);
                    if (File.Exists(destination)) throw new InvalidDataException(loop.PosName);
                    File.Copy(loop.SourcePath, destination);
                }

                foreach (var texture in textures)
                {
                    var dir = Directory.CreateDirectory(Path.Combine(tempPath, "textures", texture.Entry.Archive));
                    File.Copy(texture.SourcePath, Path.Combine(dir.FullName, texture.Entry.Name));
                }

                foreach (var effect in effects)
                {
                    var dir = Directory.CreateDirectory(Path.Combine(tempPath, "effects", effect.Entry.Archive));
                    File.Copy(effect.SourcePath, Path.Combine(dir.FullName, effect.Entry.Name));
                }
                if (textChanges.Count > 0)
                    FileUtil.WriteJsonAtomic(Path.Combine(tempPath, GameText.PatchName), textChanges);
                if (dialogues.Count > 0)
                    FileUtil.WriteJsonAtomic(Path.Combine(tempPath, DialogueScript.PatchName), dialogues);
                if (attacks.Count > 0)
                    FileUtil.WriteJsonAtomic(Path.Combine(tempPath, AttackPatch.PatchName), attacks);

                if (!string.IsNullOrWhiteSpace(request.IconPath))
                    ModIcon.SaveToMod(request.IconPath, tempPath);

                if (request.EditFolder == null)
                    Directory.Move(tempPath, finalPath);
                else
                {
                    ModEditing.WriteName(tempPath, name);
                    ModEditing.Commit(tempPath, finalPath);
                }

                return new ModCreateResult(folderName, count, totalSeconds);
            }
            finally
            {
                if (Directory.Exists(tempPath))
                {
                    try { Directory.Delete(tempPath, recursive: true); } catch { }
                }
            }
        }

        /// <summary>Converte uma faixa e grava os arquivos dela; devolve a duração em segundos.</summary>
        private static double CreateTrackFiles(
            ModTrackRequest track, string tempPath, IProgress<double> progress)
        {
            string trackName = TrackName(track.TrackNumber);

            bool writeOld = track.Target == ModMusicTarget.Old || track.Target == ModMusicTarget.Both;
            bool writeNew = track.Target == ModMusicTarget.New || track.Target == ModMusicTarget.Both;

            string firstDir = Path.Combine(tempPath, writeOld ? "bgm2" : "bgm");
            Directory.CreateDirectory(firstDir);

            string firstFile = Path.Combine(firstDir, trackName + ".opus");

            if (track.AlreadyEncoded)
            {
                MusicInstaller.ValidateTrackFile(track.AudioPath);
                File.Copy(track.AudioPath, firstFile);
                if (writeOld && writeNew)
                {
                    var newDir = Directory.CreateDirectory(Path.Combine(tempPath, "bgm"));
                    File.Copy(firstFile, Path.Combine(newDir.FullName, trackName + ".opus"));
                }
                if (track.SetLoop)
                {
                    using var opus = new GameOpusPreview(track.AudioPath);
                    WriteLoopFiles(track, tempPath, trackName, writeOld, writeNew, opus.DurationSeconds);
                }
                else if (track.ExistingLoopPath != null)
                {
                    LoopPatcher.ReadLoopFile(track.ExistingLoopPath);
                    if (writeOld) File.Copy(track.ExistingLoopPath, Path.Combine(tempPath, trackName + "o.pos"));
                    if (writeNew) File.Copy(track.ExistingLoopPath, Path.Combine(tempPath, trackName + ".pos"));
                }
                progress.Report(1);
                return 0;
            }

            ConversionResult conversion =
                GameOpusConverter.ConvertFile(track.AudioPath, firstFile, progress,
                    track.TrimStartSeconds, track.TrimEndSeconds, track.Gain);

            if (writeOld && writeNew)
            {
                string newDir = Path.Combine(tempPath, "bgm");
                Directory.CreateDirectory(newDir);
                File.Copy(firstFile, Path.Combine(newDir, trackName + ".opus"));
            }

            if (track.SetLoop)
                WriteLoopFiles(track, tempPath, trackName, writeOld, writeNew, conversion.Seconds);
            return conversion.Seconds;
        }

        private static void WriteLoopFiles(ModTrackRequest track, string tempPath, string trackName,
            bool writeOld, bool writeNew, double seconds)
        {
            double start = track.LoopStartSeconds;
            double end = track.LoopEndSeconds ?? seconds;

            if (end > seconds + 0.05)
                throw new InvalidOperationException(
                    Loc.F("Faixa {0:00}: o fim do loop ({1:0.##} s) passa da ", track.TrackNumber, end) +
                    Loc.F("duração da música ({0:0.##} s).", seconds));

            if (end > seconds)
                end = seconds;

            if (start >= end)
                throw new InvalidOperationException(
                    Loc.F("Faixa {0:00}: o início do loop ({1:0.##} s) ", track.TrackNumber, start) +
                    Loc.F("precisa ser antes do fim da música ({0:0.##} s).", end));

            uint startUnits = (uint)Math.Round(start * LoopUnitsPerSecond);
            uint endUnits = (uint)Math.Round(end * LoopUnitsPerSecond);

            byte[] pos = new byte[8];
            BitConverter.GetBytes(startUnits).CopyTo(pos, 0);
            BitConverter.GetBytes(endUnits).CopyTo(pos, 4);

            if (writeOld)
                File.WriteAllBytes(Path.Combine(tempPath, trackName + "o.pos"), pos);

            if (writeNew)
                File.WriteAllBytes(Path.Combine(tempPath, trackName + ".pos"), pos);
        }

        private static void ValidateTrack(ModTrackRequest track)
        {
            if (track.TrackNumber < 1 || track.TrackNumber > 18)
                throw new InvalidOperationException(Loc.T("Escolha uma faixa entre 01 e 18."));

            if (!File.Exists(track.AudioPath))
                throw new FileNotFoundException(
                    Loc.F("O arquivo de áudio da faixa {0:00} não foi encontrado.", track.TrackNumber),
                    track.AudioPath);

            if (track.SetLoop)
            {
                if (!double.IsFinite(track.LoopStartSeconds) || track.LoopStartSeconds < 0)
                    throw new InvalidOperationException(
                        Loc.F("Faixa {0:00}: o início do loop não pode ser negativo.", track.TrackNumber));

                if (track.LoopEndSeconds.HasValue &&
                    (!double.IsFinite(track.LoopEndSeconds.Value) || track.LoopEndSeconds.Value <= track.LoopStartSeconds))
                    throw new InvalidOperationException(
                        Loc.F("Faixa {0:00}: o fim do loop precisa ser depois do início.", track.TrackNumber));
            }
        }

        private static string TrackName(int number) => $"th06_{number:00}";

        private static IEnumerable<string> Folders(ModMusicTarget target)
        {
            if (target != ModMusicTarget.New)
                yield return "bgm2";

            if (target != ModMusicTarget.Old)
                yield return "bgm";
        }

        internal static string SanitizeName(string name)
        {
            char[] invalid = Path.GetInvalidFileNameChars();

            string clean = new string(name.Where(c => !invalid.Contains(c)).ToArray()).Trim();

            if (clean.Length > 60)
                clean = clean.Substring(0, 60).Trim();

            return clean;
        }

        /// <summary>Repassa o progresso de uma faixa para o progresso geral do mod.</summary>
        private sealed class ScaledProgress : IProgress<double>
        {
            private readonly IProgress<double>? parent;
            private readonly double offset;
            private readonly double scale;

            public ScaledProgress(IProgress<double>? parent, double offset, double scale)
            {
                this.parent = parent;
                this.offset = offset;
                this.scale = scale;
            }

            public void Report(double value) => parent?.Report(offset + value * scale);
        }
    }
}







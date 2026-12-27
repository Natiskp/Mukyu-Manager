using System.IO;
using System.Security.Cryptography;

namespace TNC.ModManager
{
    /// <summary>
    /// Troca os pontos de loop da música em data\th06MD.dat.
    ///
    /// Em vez de recriar o arquivo, altera só os 8 bytes embaralhados de cada entrada
    /// .pos, usando chaves conhecidas do th06MD.dat original da versão 1.0.8 do jogo.
    /// Por isso só funciona se o arquivo do jogo for exatamente esse original
    /// (conferido pelo SHA-256); com outra versão, o manager avisa e não mexe.
    /// </summary>
    public sealed class LoopPatcher
    {
        /// <summary>SHA-256 do th06MD.dat original conhecido (3296 bytes).</summary>
        public const string KnownOriginalSha256 =
            "9CEEFCC3AD19625078EDA0ADA6402C4888068BA47FD4F84E63E72E215B8D30D3";

        private sealed record PosEntry(string Name, int Offset, string KeyHex);

        // Nome da entrada, posição no arquivo e chave (8 bytes) que a embaralha.
        // Nomes com "o" são os loops da música antiga (pasta bgm2).
        private static readonly PosEntry[] Entries =
        {
            new("th06_01.pos", 2656, "96013C927966A0C7"),
            new("th06_01o.pos", 2672, "1954C1AAAF9C76F4"),
            new("th06_02.pos", 2688, "613AF34F2C76BAF7"),
            new("th06_02o.pos", 2704, "385280215CA0A356"),
            new("th06_03.pos", 2720, "FD73C7E1C008604B"),
            new("th06_03o.pos", 2736, "7B8762BDE1316D3C"),
            new("th06_04.pos", 2752, "DE50F42DFD33D167"),
            new("th06_04o.pos", 2768, "47774ECDDA71523A"),
            new("th06_05.pos", 2784, "0A9233483322AA9C"),
            new("th06_05o.pos", 2800, "A058C3C9F2E051E5"),
            new("th06_06.pos", 2816, "D66CC4A70EBB00A2"),
            new("th06_06o.pos", 2832, "CACDEAD8CD62CB2A"),
            new("th06_07.pos", 2848, "CF4DFFF14684CF66"),
            new("th06_07o.pos", 2864, "EBA26E3510E87C8D"),
            new("th06_08.pos", 2880, "1863E083512A53D5"),
            new("th06_08o.pos", 2896, "8EAF000B870742B8"),
            new("th06_09.pos", 2912, "423F8378A2A899EE"),
            new("th06_09o.pos", 2928, "7307226419AC9385"),
            new("th06_10.pos", 2944, "81C73864647FF2C5"),
            new("th06_10o.pos", 2960, "FE515DB8E4B98C25"),
            new("th06_11.pos", 2976, "20E35DDC2D4E7881"),
            new("th06_11o.pos", 2992, "FF61D2D67748B895"),
            new("th06_12.pos", 3008, "B1A3366658DE3722"),
            new("th06_12o.pos", 3024, "049C17997C630D7C"),
            new("th06_13.pos", 3040, "1942A6290EE4BE17"),
            new("th06_13o.pos", 3056, "5CCBAB607BC5FB35"),
            new("th06_14.pos", 3072, "A7D3BC2EE195C9FB"),
            new("th06_14o.pos", 3088, "7DF4DBAC97A4AAE6"),
            new("th06_15.pos", 3104, "7FCECAF8A6DE2356"),
            new("th06_15o.pos", 3120, "5D6E0FB13AD449DC"),
            new("th06_16.pos", 3136, "5646C9ED3AB68298"),
            new("th06_16o.pos", 3152, "7204F8CFD9DAA675"),
            new("th06_17.pos", 3168, "95EE03D2D7F79A3E"),
            new("th06_17o.pos", 3184, "0BDA7162691E248D"),
            new("th06_18.pos", 3200, "2D0FC03BF9A50242"),
            new("th06_18o.pos", 3216, "54A8ADF52D313915"),
        };

        private static readonly Dictionary<string, PosEntry> ByName =
            Entries.ToDictionary(e => e.Name, StringComparer.OrdinalIgnoreCase);

        private readonly string mdPath;
        private readonly string backupPath;
        private readonly string backupFolder;

        public LoopPatcher(string dataDir, string backupRoot)
        {
            mdPath = Path.Combine(dataDir, "th06MD.dat");
            backupFolder = backupRoot;
            backupPath = Path.Combine(backupRoot, "th06MD.dat");
        }

        public static bool IsKnownPos(string name) => ByName.ContainsKey(name);

        /// <summary>
        /// Lê um arquivo .pos de mod: dois números de 32 bits (início e fim do loop,
        /// em amostras a 44,1 kHz).
        /// </summary>
        public static (uint Start, uint End) ReadLoopFile(string path)
        {
            var info = new FileInfo(path);

            if (info.Length != 8)
                throw new InvalidDataException(
                    Loc.F("{0}: um arquivo .pos deve ter exatamente 8 bytes.", info.Name));

            byte[] bytes = File.ReadAllBytes(path);

            uint start = BitConverter.ToUInt32(bytes, 0);
            uint end = BitConverter.ToUInt32(bytes, 4);

            if (end == 0 || start >= end)
                throw new InvalidDataException(
                    Loc.F("{0}: o início do loop deve ser menor que o fim.", info.Name));

            return (start, end);
        }

        private static bool IsOurs(MdRecord rec, string currentHash)
        {
            if (rec.InstalledSha256.Length > 0 && currentHash == rec.InstalledSha256)
                return true;

            return rec.PendingSha256.Length > 0 && currentHash == rec.PendingSha256;
        }

        /// <summary>
        /// Confere, sem escrever nada, se dá para aplicar os loops. Devolve o conteúdo
        /// original do th06MD.dat sobre o qual os loops serão aplicados (ou null se não
        /// há loops a aplicar). Lança exceção se a versão do arquivo não for reconhecida.
        /// </summary>
        public byte[]? PrepareBase(
            IReadOnlyDictionary<string, (uint Start, uint End)> loops,
            InstallState state)
        {
            if (loops.Count == 0)
                return null;

            if (!File.Exists(mdPath))
                throw new InvalidOperationException(
                    Loc.T("O arquivo data\\th06MD.dat não foi encontrado na pasta do jogo."));

            string current = FileUtil.HashFile(mdPath);

            if (current == KnownOriginalSha256)
                return File.ReadAllBytes(mdPath);

            if (state.Md != null && IsOurs(state.Md, current))
            {
                if (!File.Exists(backupPath) ||
                    FileUtil.HashFile(backupPath) != KnownOriginalSha256)
                {
                    throw new InvalidOperationException(
                        Loc.T("O backup do th06MD.dat não foi encontrado ou está corrompido. ") +
                        Loc.T("Use \"Verificar integridade dos arquivos locais\" na Steam e ") +
                        Loc.T("tente de novo."));
                }

                return File.ReadAllBytes(backupPath);
            }

            throw new InvalidOperationException(
                Loc.T("O th06MD.dat do jogo não é a versão que o Mukyu Manager conhece ") +
                Loc.T("(talvez o jogo tenha sido atualizado ou o arquivo tenha sido alterado). ") +
                Loc.T("Os loops personalizados não podem ser aplicados.\n\n") +
                Loc.T("Desmarque os mods que trazem arquivos .pos, ou use \"Verificar ") +
                Loc.T("integridade dos arquivos locais\" na Steam."));
        }

        /// <summary>Aplica os loops (ou restaura o original se não houver nenhum).</summary>
        public void Apply(
            IReadOnlyDictionary<string, (uint Start, uint End)> loops,
            byte[]? baseBytes,
            InstallState state,
            InstallResult result,
            Action saveState)
        {
            if (loops.Count == 0 || baseBytes == null)
            {
                RestoreIfNeeded(state, result, saveState);
                return;
            }

            byte[] patched = (byte[])baseBytes.Clone();

            foreach (var pair in loops)
            {
                PosEntry entry = ByName[pair.Key];
                byte[] key = Convert.FromHexString(entry.KeyHex);

                byte[] plain = new byte[8];
                BitConverter.GetBytes(pair.Value.Start).CopyTo(plain, 0);
                BitConverter.GetBytes(pair.Value.End).CopyTo(plain, 4);

                for (int i = 0; i < 8; i++)
                    patched[entry.Offset + i] = (byte)(plain[i] ^ key[i]);
            }

            string patchedHash = Convert.ToHexString(SHA256.HashData(patched));
            string current = FileUtil.HashFile(mdPath);

            // Guarda o original antes de alterar, se ainda não há backup válido.
            if (current == KnownOriginalSha256 &&
                (!File.Exists(backupPath) ||
                 FileUtil.HashFile(backupPath) != KnownOriginalSha256))
            {
                Directory.CreateDirectory(backupFolder);
                FileUtil.CopyAtomic(mdPath, backupPath);

                if (FileUtil.HashFile(backupPath) != KnownOriginalSha256)
                    throw new IOException(Loc.T("Não foi possível conferir o backup do th06MD.dat."));
            }

            MdRecord rec = state.Md ?? new MdRecord();
            rec.OriginalSha256 = KnownOriginalSha256;
            state.Md = rec;

            if (current == patchedHash && rec.InstalledSha256 == patchedHash)
            {
                result.LoopsApplied = loops.Count;
                return;
            }

            // Registra a intenção antes de gravar, para se recuperar de uma interrupção.
            rec.PendingSha256 = patchedHash;
            saveState();

            FileUtil.WriteAtomic(mdPath, patched);

            if (FileUtil.HashFile(mdPath) != patchedHash)
                throw new IOException(Loc.T("Não foi possível conferir o th06MD.dat depois de gravar."));

            rec.InstalledSha256 = patchedHash;
            rec.PendingSha256 = "";
            saveState();

            result.LoopsApplied = loops.Count;
        }

        private void RestoreIfNeeded(InstallState state, InstallResult result, Action saveState)
        {
            MdRecord? rec = state.Md;

            if (rec == null)
                return;

            if (!File.Exists(mdPath))
            {
                result.Messages.Add(Loc.T("th06MD.dat: o arquivo não existe mais no jogo; registro descartado."));
            }
            else
            {
                string current = FileUtil.HashFile(mdPath);

                if (current == KnownOriginalSha256)
                {
                    // Já está como o jogo o entregou.
                }
                else if (IsOurs(rec, current))
                {
                    if (File.Exists(backupPath) &&
                        FileUtil.HashFile(backupPath) == KnownOriginalSha256)
                    {
                        FileUtil.CopyAtomic(backupPath, mdPath);

                        if (FileUtil.HashFile(mdPath) != KnownOriginalSha256)
                            throw new IOException(
                                Loc.T("Não foi possível conferir o th06MD.dat depois de restaurar."));

                        result.LoopsRestored = 1;
                    }
                    else
                    {
                        result.Messages.Add(
                            Loc.T("th06MD.dat: o backup não foi encontrado ou está corrompido. ") +
                            Loc.T("Use \"Verificar integridade dos arquivos locais\" na Steam ") +
                            Loc.T("para recuperar o original."));
                    }
                }
                else
                {
                    result.Messages.Add(
                        Loc.T("th06MD.dat: o arquivo foi alterado fora do Mukyu Manager ") +
                        Loc.T("(talvez por uma atualização do jogo). Mantive a versão atual."));
                }
            }

            state.Md = null;
            saveState();

            try
            {
                if (File.Exists(backupPath))
                    File.Delete(backupPath);
            }
            catch
            {
                // Um backup que sobrou não atrapalha; será sobrescrito na próxima vez.
            }
        }
    }
}

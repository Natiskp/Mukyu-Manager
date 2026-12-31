using System.ComponentModel;
using System.Windows.Media;
using System.Text.RegularExpressions;

namespace TNC.ModManager
{
    /// <summary>
    /// Um mod importado, como aparece na lista de "Meus Mods".
    /// </summary>
    public sealed class ModItem : INotifyPropertyChanged
    {
        private bool isActive;
        private bool isApplied;
        private ImageSource? icon;

        public ModItem(string folderName, MusicModContent content, bool isActive, string? customName = null)
        {
            FolderName = folderName;
            Content = content;
            IsCompatible = !content.IsEmpty;
            this.isActive = IsCompatible && isActive;

            // A pasta importada termina com _yyyyMMdd_HHmmss; isso não precisa aparecer.
            DisplayName = string.IsNullOrWhiteSpace(customName) ? Regex.Replace(folderName, @"_\d{8}_\d{6}$", "") : customName;

            if (!IsCompatible)
            {
                Summary = Loc.T("Sem conteúdo de mod compatível.");
            }
            else
            {
                int oldTracks = content.Tracks.Count(
                    t => t.Folder == MusicModScanner.OldMusicFolder);

                int newTracks = content.Tracks.Count(
                    t => t.Folder == MusicModScanner.NewMusicFolder);

                var parts = new List<string>();

                if (oldTracks > 0)
                    parts.Add(Loc.F("{0} faixa(s) do Clássico", oldTracks));

                if (newTracks > 0)
                    parts.Add(Loc.F("{0} faixa(s) do Novo Clássico", newTracks));

                if (content.Loops.Count > 0)
                    parts.Add(Loc.F("{0} loop(s)", content.Loops.Count));

                if (content.Effects.Count > 0)
                    parts.Add(Loc.F("{0} efeito(s) sonoro(s)", content.Effects.Count));
                if (content.DialogueEdits.Count > 0)
                    parts.Add(Loc.F("{0} alteração(ões) de diálogo", content.DialogueEdits.Count));
                if (content.TextChanges.Count > 0)
                    parts.Add(Loc.F("{0} texto(s)", content.TextChanges.Count));
                if (content.AttackChanges.Count > 0)
                    parts.Add(Loc.English ? $"{content.AttackChanges.Count} attack changes" : $"{content.AttackChanges.Count} alterações de ataque");
                if (content.Textures.Count > 0)
                    parts.Add(Loc.F("{0} textura(s)", content.Textures.Count));

                Summary = (content.Textures.Count == 0 && content.TextChanges.Count == 0 && content.Effects.Count == 0 && content.DialogueEdits.Count == 0 && content.AttackChanges.Count == 0 ? Loc.T("Música: ") : "") + string.Join(", ", parts);
            }
        }

        /// <summary>Nome da pasta dentro de ImportedMods (identificador do mod).</summary>
        public string FolderName { get; }
        internal MusicModContent Content { get; }
        public bool HasAudio => Content.Tracks.Count > 0 || Content.Effects.Count > 0;

        public string DisplayName { get; }

        public string Summary { get; }

        /// <summary>False quando o mod não tem nada que o manager saiba instalar.</summary>
        public bool IsCompatible { get; }

        /// <summary>Marcado na lista (seleção atual, ainda não necessariamente salva).</summary>
        public bool IsActive
        {
            get => isActive;
            set
            {
                if (isActive == value)
                    return;

                isActive = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsActive)));
            }
        }

        /// <summary>True quando o mod está aplicado no jogo (o último Salvar o incluiu).</summary>
        public bool IsApplied
        {
            get => isApplied;
            set
            {
                if (isApplied == value)
                    return;

                isApplied = value;

                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsApplied)));
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(StatusText)));
            }
        }

        public string StatusText => IsApplied ? Loc.T("Aplicado no jogo") : Loc.T("Não aplicado");

        /// <summary>Imagem do mod (quadrada, no mínimo 64x64); null se ele não tiver uma.</summary>
        public ImageSource? Icon
        {
            get => icon;
            set
            {
                icon = value;

                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Icon)));
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(HasIcon)));
            }
        }

        public bool HasIcon => icon != null;

        public event PropertyChangedEventHandler? PropertyChanged;
    }
}






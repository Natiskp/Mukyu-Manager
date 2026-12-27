namespace TNC.ModManager
{
    /// <summary>Uma faixa já adicionada à lista do mod que está sendo criado.</summary>
    public sealed class PendingTrackItem
    {
        public PendingTrackItem(ModTrackRequest request, string display)
        {
            Request = request;
            Display = display;
        }

        public ModTrackRequest Request { get; }

        public string Display { get; }
    }
}

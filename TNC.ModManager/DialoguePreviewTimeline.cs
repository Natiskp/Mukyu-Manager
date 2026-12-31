using System.IO;

namespace TNC.ModManager;

internal sealed record DialoguePreviewFrame(int Scene, IReadOnlyList<DialogueLine> Lines, string Text,
    DialogueLine? LeftPortrait, DialogueLine? RightPortrait, int MusicSlot, IReadOnlyList<int> MusicEvents,
    IReadOnlyList<DialoguePortraitCue> PortraitCues, bool SceneEnd = false, string Introduction = "", int? IntroductionTime = null);

internal static class DialoguePreviewTimeline
{
    internal static List<DialoguePreviewFrame> Build(string data, int stage, string route,
        IReadOnlyDictionary<string, string> text, IReadOnlyCollection<DialogueEdit> edits)
    {
        var temp = Directory.CreateTempSubdirectory("MukyuDialoguePreview-");
        try
        {
            var entry = new TextureEntry("th06ST.dat", $"msg{stage}.dat");
            string path = Path.Combine(temp.FullName, entry.Name);
            TextureCatalog.Export(data, entry, path);
            return Build(File.ReadAllBytes(path), stage, route, text, edits);
        }
        finally { temp.Delete(true); }
    }

    internal static List<DialoguePreviewFrame> Build(byte[] original, int stage, string route,
        IReadOnlyDictionary<string, string> text, IReadOnlyCollection<DialogueEdit> edits)
    {
        var relevant = edits.Where(e => e.Stage == stage && e.Route == route).ToArray();
        byte[] script = relevant.Length == 0 ? original : DialogueScript.Patch(original, stage, relevant);
        var lines = DialogueCatalog.Parse(script, stage).Where(row => row.Route == route).ToArray();
        var cues = DialogueScript.MusicCues(script, stage).Where(cue => cue.Route == route).ToArray();
        var portraitCues = DialogueScript.PortraitCues(script, route);
        var newText = relevant.Where(e => e.IsBox).SelectMany(e => new[]
        {
            new KeyValuePair<string,string>(e.Key(0), e.FirstLine),
            new KeyValuePair<string,string>(e.Key(1), e.SecondLine)
        }).ToDictionary(p => p.Key, p => p.Value, StringComparer.Ordinal);
        string LineText(DialogueLine line) => newText.TryGetValue(line.Key, out string? added) ? added :
            text.TryGetValue(line.Key, out string? value) ? value : "";

        var frames = new List<DialoguePreviewFrame>();
        int music = 0;
        foreach (int scene in lines.Select(line => line.Scene).Concat(cues.Select(cue => cue.Scene)).Distinct().Order())
        {
            var sceneLines = lines.Where(line => line.Scene == scene).ToArray();
            var sceneCues = cues.Where(cue => cue.Scene == scene).ToArray();
            DialogueLine? left = null, right = null;
            string introduction = "";
            if (sceneLines.Length == 0)
            {
                var events = sceneCues.Select(cue => cue.Slot).ToArray();
                if (events.Length > 0) music = events[^1];
                frames.Add(new(scene, [], "", null, null, music, events, portraitCues.Where(cue => cue.Scene == scene).ToArray()));
                continue;
            }
            for (int i = 0; i < sceneLines.Length; i++)
            {
                bool firstInScene = i == 0;
                var line = sceneLines[i];
                var box = new List<DialogueLine> { line };
                if (i + 1 < sceneLines.Length && line.Key.EndsWith("_0", StringComparison.Ordinal) &&
                    sceneLines[i + 1].Key == line.Key[..^1] + "1")
                    box.Add(sceneLines[++i]);

                foreach (var row in box)
                {
                    if (row.Face is "face00" or "face01") left = row;
                    else if (row.Face != null) right = row;
                }

                var events = sceneCues.Where(cue =>
                    (firstInScene && cue.AnchorKey == null || box.Any(row => row.Key == cue.AnchorKey)))
                    .Select(cue => cue.Slot).ToArray();
                if (events.Length > 0) music = events[^1];
                string value = string.Join("\n", box.Select(LineText)).TrimEnd('\n');
                var motions = portraitCues.Where(cue => cue.Scene == scene && !cue.AfterLast &&
                    box.Any(row => row.Key == cue.AnchorKey)).ToArray();
                if (box.All(row => row.Speaker == "Apresentação"))
                {
                    introduction = value;
                    if (frames.Count > 0 && frames[^1].Scene == scene)
                    {
                        var previous = frames[^1];
                        frames[^1] = previous with
                        {
                            Introduction = introduction,
                            IntroductionTime = line.Time,
                            MusicSlot = music,
                            MusicEvents = previous.MusicEvents.Concat(events).ToArray(),
                            PortraitCues = previous.PortraitCues.Concat(motions).ToArray()
                        };
                        continue;
                    }
                    value = "";
                }
                frames.Add(new(scene, box, value, left, right, music, events, motions,
                    Introduction: introduction, IntroductionTime: box.All(row => row.Speaker == "Apresentação") ? line.Time : null));
            }
            var closing = portraitCues.Where(cue => cue.Scene == scene && cue.AfterLast).ToArray();
            if (closing.Length > 0)
                frames.Add(new(scene, [], "", left, right, music, [], closing, true));
        }
        return frames;
    }
}

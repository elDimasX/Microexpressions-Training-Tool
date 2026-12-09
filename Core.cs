using System.ComponentModel;
using System.IO;
using System.Runtime.CompilerServices;

namespace Microexpressions;

public abstract class Observable : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;
    protected void Changed([CallerMemberName] string? property = null) => PropertyChanged?.Invoke(this, new(property));
}

public sealed class EmotionOption(string key, string pt, string en, string geometry, int shortcut) : Observable
{
    public string Key { get; } = key;
    public string Portuguese { get; } = pt;
    public string English { get; } = en;
    public string Geometry { get; } = geometry;
    public int Shortcut { get; } = shortcut;
    public string Label { get; private set; } = pt;
    public bool? Correct { get; private set; }
    public string Marker { get; private set; } = shortcut.ToString();
    public void Translate(bool english) { Label = english ? English : Portuguese; Changed(nameof(Label)); }
    public void Mark(bool? correct)
    {
        Correct = correct;
        Marker = correct switch { true => "✓", false => "×", _ => Shortcut.ToString() };
        Changed(nameof(Correct)); Changed(nameof(Marker));
    }
}

public sealed record VideoClip(string Path, string Emotion);

public sealed class TrainingSession
{
    public static readonly string[] Keys = ["Happiness", "Sadness", "Anger", "Surprise", "Fear", "Disgust", "Contempt", "Neutral"];
    private List<VideoClip> queue = [];
    public IReadOnlyList<VideoClip> Clips => queue;
    public VideoClip? Current => queue.Count == 0 ? null : queue[Index];
    public int Index { get; private set; }
    public bool Solved { get; private set; }
    public bool Load(string? folder)
    {
        // Stage the catalog before replacing the active session, so a failed folder read is harmless.
        var clips = new List<VideoClip>();
        if (folder is not null && Directory.Exists(folder))
        {
            foreach (var file in Directory.EnumerateFiles(folder, "*", new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true }))
            {
                if (!string.Equals(System.IO.Path.GetExtension(file), ".mp4", StringComparison.OrdinalIgnoreCase)) continue;
                var relative = System.IO.Path.GetRelativePath(folder, file);
                var category = relative.Split(System.IO.Path.DirectorySeparatorChar, System.IO.Path.AltDirectorySeparatorChar)[0];
                var canonical = Keys.FirstOrDefault(k => k.Equals(category, StringComparison.OrdinalIgnoreCase));
                if (canonical is not null) clips.Add(new(file, canonical));
            }
        }
        Random.Shared.Shuffle(System.Runtime.InteropServices.CollectionsMarshal.AsSpan(clips));
        queue = clips;
        Index = 0; Solved = false;
        return queue.Count > 0;
    }
    public bool Answer(string emotion)
    {
        if (Current is null || Solved) return false;
        Solved = string.Equals(Current.Emotion, emotion, StringComparison.OrdinalIgnoreCase);
        return Solved;
    }
    internal void UseCatalog(TrainingSession candidate)
    {
        queue = candidate.queue;
        Index = 0;
        Solved = false;
    }

    internal void ApplyVideoMoves(IReadOnlyDictionary<string, VideoClip> moves)
    {
        for (var index = 0; index < queue.Count; index++)
            if (moves.TryGetValue(queue[index].Path, out var replacement))
                queue[index] = replacement;
        Solved = false;
    }

    internal void AddClips(string folder, IReadOnlyList<string> files)
    {
        var paths = queue.Select(clip => clip.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var file in files)
        {
            var path = Path.Combine(folder, file);
            if (paths.Add(path)) queue.Add(new VideoClip(path, Path.GetDirectoryName(file)!));
        }
    }

    public bool Next(bool skipFailedMedia = false)
    {
        if (Current is null || (!Solved && !skipFailedMedia)) return false;
        var previous = Current.Path;
        Index++;
        if (Index >= queue.Count)
        {
            Random.Shared.Shuffle(System.Runtime.InteropServices.CollectionsMarshal.AsSpan(queue));
            Index = 0;
            if (queue.Count > 1 && queue[0].Path == previous) (queue[0], queue[1]) = (queue[1], queue[0]);
        }
        Solved = false;
        return true;
    }
    internal static string FindVideoFolder(string programFolder, string? configured)
    {
        const string legacy = "!Videos";
        if (configured is not null)
        {
            // Older preferences can point to the previous name after the folder was renamed.
            if (!Directory.Exists(configured) &&
                Path.GetFileName(Path.TrimEndingDirectorySeparator(configured)).Equals(legacy, StringComparison.OrdinalIgnoreCase) &&
                Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(configured)) is { } parent)
            {
                var renamed = Path.Combine(parent, Preferences.VideoDirectory);
                if (Directory.Exists(renamed)) return renamed;
            }
            return configured;
        }

        var standard = Path.Combine(programFolder, Preferences.VideoDirectory);
        if (Directory.Exists(standard)) return standard;
        for (var dir = new DirectoryInfo(programFolder); dir is not null; dir = dir.Parent)
            foreach (var relative in new[] { legacy, Path.Combine("bin", "x64", "Release", legacy) })
            {
                var folder = Path.Combine(dir.FullName, relative);
                if (Directory.Exists(folder)) return folder;
            }
        return standard;
    }
}

public sealed class Workspace : Observable
{
    public TrainingSession Session { get; } = new();
    public Preferences Preferences { get; private set; }
    public bool English => Preferences.English;
    public Dictionary<string, string> Copy { get; private set; } = [];
    public List<EmotionOption> Emotions { get; } =
    [
        new("Happiness", "Felicidade", "Happiness", "M8,11 L8,12 M16,11 L16,12 M7,15 Q12,21 17,15", 1),
        new("Sadness", "Tristeza", "Sadness", "M7,10 L9,9 M15,9 L17,10 M8,12 L8,13 M16,12 L16,13 M8,18 Q12,13 16,18", 2),
        new("Anger", "Raiva", "Anger", "M6,9 L10,11 M14,11 L18,9 M8,12 L8,13 M16,12 L16,13 M8,18 Q12,15 16,18", 3),
        new("Surprise", "Surpresa", "Surprise", "M7,8 Q8,6 10,8 M14,8 Q16,6 17,8 M8,10 L8,12 M16,10 L16,12 M12,14 C8,14 8,20 12,20 C16,20 16,14 12,14", 4),
        new("Fear", "Medo", "Fear", "M6,9 L10,7 M14,7 L18,9 M8,11 L8,13 M16,11 L16,13 M8,18 Q12,13 16,18 Z", 5),
        new("Disgust", "Nojo", "Disgust", "M6,10 L10,11 M14,11 L18,10 M8,12 L8,13 M16,12 L16,13 M10,14 L12,12 L14,14 M8,18 Q10,15 12,17 Q14,19 16,16", 6),
        new("Contempt", "Desprezo", "Contempt", "M6,9 L10,9 M14,9 L18,8 M8,11 L8,12 M16,11 L16,12 M8,17 Q14,18 17,14", 7),
        new("Neutral", "Neutro", "Neutral", "M8,10 L8,12 M16,10 L16,12 M8,17 L16,17", 8)
    ];
    public string Counter => $"{(Session.Current is null ? 0 : Session.Index + 1):D2} / {Session.Clips.Count:D2}";
    public string CurrentVideoTitle => Preferences.DeveloperMode && Preferences.ShowVideoTitle && Session.Current is { } clip
        ? Path.GetFileNameWithoutExtension(clip.Path)
        : "";
    public string CatalogLabel
    {
        get
        {
            var videoCount = Session.Clips.Count;
            var categoryCount = Session.Clips.Select(clip => clip.Emotion).Distinct().Count();
            return $"{videoCount} {Copy[videoCount == 1 ? "Video" : "Videos"]}  ·  {categoryCount} {Copy[categoryCount == 1 ? "Category" : "Categories"]}";
        }
    }
    public Workspace(bool verification = false) { Preferences = verification ? new() : Preferences.Read(); Translate(); }
    public void Translate()
    {
        Copy = Texts.Get(English);
        foreach (var emotion in Emotions) emotion.Translate(English);
        Changed(nameof(Copy)); Changed(nameof(English)); Refresh();
    }
    public void Refresh()
    {
        Changed(nameof(Counter));
        Changed(nameof(CatalogLabel));
        Changed(nameof(CurrentVideoTitle));
    }
    public void ApplyPreferences(Preferences preferences)
    {
        Preferences = preferences;
        Changed(nameof(Preferences));
        Changed(nameof(CurrentVideoTitle));
    }
}

public static class Texts
{
    public static Dictionary<string, string> Get(bool english)
    {
        Dictionary<string, (string pt, string en)> values = new()
        {
            ["Practice"] = ("Praticar", "Practice"), ["Library"] = ("Biblioteca", "Library"),
            ["Help"] = ("Como praticar", "How to practice"),
            ["Support"] = ("Apoiar o projeto", "Support the project"), ["Language"] = ("PT  /  EN", "EN  /  PT"),
            ["Offline"] = ("100% offline", "100% offline"),
            ["Title"] = ("Treino de microexpressões", "Microexpression training"),
            ["Subtitle"] = ("Treine seu olhar para perceber os detalhes de cada expressão.", "Train your eye to notice the details in every expression."),
            ["Exercise"] = ("Exercício", "Exercise"), ["Play"] = ("Reproduzir", "Play video"),
            ["PlaybackProgress"] = ("Progresso do vídeo", "Video progress"),
            ["Replay"] = ("Rever vídeo", "Replay video"), ["Pause"] = ("Pausar", "Pause"),
            ["Question"] = ("Qual é a emoção?", "Which emotion did you see?"),
            ["Choose"] = ("Use os botões ou as teclas de 1 a 8.", "Use the buttons or press 1–8."),
            ["Next"] = ("Próximo vídeo", "Next video"),
            ["Hint"] = ("Dica de reprodução", "Playback tip"),
            ["HintBody"] = ("Você pode rever o vídeo quando quiser.", "Replay the video whenever you need."),
            ["Waiting"] = ("Aguardando vídeo", "Waiting for video"),
            ["WaitingBody"] = ("As emoções ficam disponíveis quando o vídeo carregar.", "You can choose an emotion once the video loads."),
            ["Unavailable"] = ("Vídeo indisponível", "Video unavailable"),
            ["UnavailableBody"] = ("Avance para continuar o treino.", "Move on to keep practicing."),
            ["Correct"] = ("Resposta correta", "Correct answer"),
            ["CorrectBody"] = ("Você identificou {0}.", "You identified {0}."),
            ["Wrong"] = ("Tente outra emoção", "Try another emotion"),
            ["WrongBody"] = ("Você escolheu {0}. Reveja o vídeo e tente de novo.", "You picked {0}. Replay the video and try again."),
            ["Tip"] = ("Observe a testa, os olhos e a boca. Depois, considere a expressão como um todo.", "Notice the forehead, eyes and mouth. Then consider the expression as a whole."),
            ["KeyEmotion"] = ("Escolher emoção", "Choose emotion"), ["KeySpace"] = ("Espaço", "Space"),
            ["KeyReplay"] = ("Rever vídeo", "Replay video"), ["KeyNext"] = ("Avançar", "Next video"),
            ["Video"] = ("vídeo", "video"), ["Videos"] = ("vídeos", "videos"),
            ["Category"] = ("categoria", "category"), ["Categories"] = ("categorias", "categories"),
            ["LocalCollection"] = ("Acervo local", "Local collection"),
            ["LibraryTitle"] = ("Seu acervo de expressões", "Your expression collection"),
            ["LibraryBody"] = ("Os vídeos são lidos diretamente das pastas de emoções.", "Videos are read directly from the emotion folders."),
            ["ChangeFolder"] = ("Escolher pasta de vídeos", "Choose video folder"), ["Folder"] = ("PASTA DO ACERVO", "COLLECTION FOLDER"),
            ["Close"] = ("Fechar", "Close"), ["HelpTitle"] = ("Eduque o seu olhar.", "Train your eye."),
            ["Step1"] = ("Observe o vídeo", "Watch the video"),
            ["Step1Body"] = ("Clique em Reproduzir e acompanhe as mudanças no rosto.", "Click Play video and watch the changes in the face."),
            ["Step2"] = ("Escolha uma emoção", "Choose an emotion"),
            ["Step2Body"] = ("Use os cartões ou as teclas de 1 a 8. Errou? Reveja e tente de novo.", "Use the cards or keys 1 to 8. Missed it? Replay and try again."),
            ["Step3"] = ("Avance ao acertar", "Move on after a correct answer"),
            ["Step3Body"] = ("Ao acertar, avance para o próximo vídeo. Cada detalhe é uma nova oportunidade de aprender.", "After a correct answer, move to the next video. Every detail is a new opportunity to learn."),
            ["SupportTitle"] = ("Feito para compartilhar.", "Made to be shared."),
            ["SupportBody"] = ("Este projeto é gratuito. Se ele ajuda no seu treino, você pode apoiar o trabalho do criador.", "This project is free. If it helps your practice, you can support the creator's work."),
            ["Empty"] = ("Nenhum vídeo carregado", "No videos loaded"),
            ["EmptyBody"] = ("Selecione a pasta Videos ou outro acervo com subpastas por emoção.", "Select the Videos folder or another library with emotion subfolders."),
            ["NoFolder"] = ("Nenhuma pasta selecionada", "No folder selected"),
            ["Loading"] = ("Preparando vídeo…", "Preparing video…"),
            ["MediaError"] = ("Não foi possível reproduzir este vídeo.", "This video could not be played."),
            ["MediaErrorBody"] = ("Tente outro vídeo ou verifique o arquivo e o suporte a MP4 do Windows.", "Try another video or check the file and Windows MP4 support."),
            ["Skip"] = ("Tentar próximo vídeo", "Try next video"),
            ["FolderError"] = ("Não foi possível abrir essa pasta.", "This folder could not be opened."),
            ["FolderEmpty"] = ("Nenhum MP4 reconhecido. Escolha uma pasta com subpastas como Anger, Happiness e Surprise.", "No recognized MP4 files. Choose a folder with subfolders such as Anger, Happiness and Surprise."),
            ["SaveError"] = ("A preferência vale nesta sessão, mas não pôde ser salva.", "The preference applies to this session but could not be saved."),
            ["Speed"] = ("Velocidade de reprodução", "Playback speed"),
            ["Minimize"] = ("Minimizar", "Minimize"), ["Maximize"] = ("Maximizar / restaurar", "Maximize / restore")
        };
        foreach (var entry in CreationCopy.Values) values.Add(entry.Key, entry.Value);
        return values.ToDictionary(pair => pair.Key, pair => english ? pair.Value.en : pair.Value.pt);
    }
}

namespace VAANI.Shell.ViewModels;

/// <summary>Asks the person to choose a file (a model, for example). Null = cancelled. The real one is WpfFilePicker (Composition); tests pass a fake.</summary>
public interface IFilePicker
{
    /// <param name="filter">Windows filter text such as "Whisper ggml model (*.bin)|*.bin".</param>
    /// <param name="currentPath">The path now in the box (may be empty): the dialog starts there.</param>
    string? PickFile(string filter, string? currentPath);
}

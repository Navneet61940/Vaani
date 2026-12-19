// Owner 2026-12-15: an attach button in the chat bar puts a chosen file or folder path into the message (the pickers are Windows' own; nothing is
// read or opened by attaching). A folder path + a change request then reaches the repo-fix note.
using VAANI.Shell.ViewModels;
using VAANI.Wiring.RepoFix;
using Xunit;

namespace VAANI.Tests.Shell;

public sealed class AttachPathTests
{
    private static ConversationViewModel Vm()
    {
        var chip = new LanguageChipViewModel();
        return new ConversationViewModel(new VAANI.Shell.UnavailableConversationPort(), new VAANI.Shell.UnavailableVoicePort(), new MicViewModel(), chip, a => a());
    }

    [Fact]
    public void An_attached_folder_goes_after_the_typed_text()
    {
        var vm = Vm();
        vm.InputText = "fix the bug in";
        vm.AttachPath(@"D:\code\my app");
        Assert.Equal(@"fix the bug in D:\code\my app ", vm.InputText);
    }

    [Fact]
    public void An_attached_path_in_an_empty_box_stands_alone()
    {
        var vm = Vm();
        vm.AttachPath(@"D:\docs\report.pdf");
        Assert.Equal(@"D:\docs\report.pdf ", vm.InputText);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void A_cancelled_picker_changes_nothing(string? path)
    {
        var vm = Vm();
        vm.InputText = "hello";
        vm.AttachPath(path);
        Assert.Equal("hello", vm.InputText);
    }

    [Fact]
    public void The_commands_use_the_pickers()
    {
        var vm = Vm();
        vm.PickFile = () => @"D:\docs\a.pdf";
        vm.PickFolder = () => @"D:\code\app";
        vm.AttachFileCommand.Execute(null);
        vm.AttachFolderCommand.Execute(null);
        Assert.Equal(@"D:\docs\a.pdf D:\code\app ", vm.InputText);
        Assert.True(vm.SendCommand.CanExecute(null));
    }

    [Fact]
    public void Without_pickers_the_commands_do_nothing()
    {
        var vm = Vm();
        vm.AttachFileCommand.Execute(null);
        Assert.Equal("", vm.InputText);
    }

    [Fact]
    public void An_attached_folder_with_a_change_request_reaches_the_repo_fix_note()
    {
        var folder = Path.GetTempPath().TrimEnd('\\');
        var vm = Vm();
        vm.InputText = "please fix the failing test in";
        vm.AttachPath(folder);
        var hint = RepoFixWiring.Hint(vm.InputText, new RepoFixSentences());
        Assert.NotNull(hint);
        Assert.Contains(folder, hint);
    }

    [Theory]
    [InlineData("attach")]
    [InlineData("attach.file")]
    [InlineData("attach.folder")]
    public void The_attach_texts_exist_in_three_languages(string key)
    {
        var en = VAANI.Shell.Theme.UiText.Get(key, VAANI.Shell.Theme.UiLanguage.English);
        var hi = VAANI.Shell.Theme.UiText.Get(key, VAANI.Shell.Theme.UiLanguage.Hindi);
        var hg = VAANI.Shell.Theme.UiText.Get(key, VAANI.Shell.Theme.UiLanguage.Hinglish);
        Assert.False(string.IsNullOrWhiteSpace(en));
        Assert.Contains(hi, c => c >= 'ऀ' && c <= 'ॿ');
        Assert.DoesNotContain(hg, c => c >= 'ऀ' && c <= 'ॿ');
        Assert.NotEqual(en, key);
    }

    [Fact]
    public void The_chat_bar_has_the_attach_button_with_its_menu()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "src", "VAANI.Shell", "Views", "ConversationView.xaml"))) root = root.Parent;
        if (root is null) return;
        var xaml = File.ReadAllText(Path.Combine(root.FullName, "src", "VAANI.Shell", "Views", "ConversationView.xaml"));
        Assert.Contains("x:Name=\"AttachButton\"", xaml);
        Assert.Contains("AttachFileCommand", xaml);
        Assert.Contains("AttachFolderCommand", xaml);
        Assert.Contains("AutomationProperties.Name=\"Attach a file or folder\"", xaml);
    }
}

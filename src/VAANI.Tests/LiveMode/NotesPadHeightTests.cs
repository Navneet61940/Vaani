using VAANI.Shell.Overlay; using VAANI.Wiring.LiveMode;
using System.Windows.Threading;
using Xunit;
namespace VAANI.Tests.LiveMode;

/// <summary>Owner QA 2026-12-19 (photos): the notes card stayed at its first, header-only height while the points were added, so the notes were cut off.</summary>
public sealed class NotesPadHeightTests
{
    [Fact]
    public void The_notes_card_grows_as_the_points_are_added()
    {
        var heights = new List<double>(); Exception? err = null;
        var t = new Thread(() =>
        {
            try
            {
                OverlayCardWindow.Animations = false;
                var w = new LiveNotesPadWindow();
                var pts = new[] { "Tokens are small pieces of text a model reads.", "A tokenizer splits text into those pieces and maps each to a number.", "Embeddings turn the numbers into vectors that carry meaning.", "The model works on vectors, not on letters." };
                for (var n = 0; n <= pts.Length; n++)
                {
                    w.Render(LiveNotesOverlay.Rows(new LiveNotes("Overview", pts.Take(n).ToList(), "", "pages 1-4")));
                    Dispatcher.CurrentDispatcher.Invoke(DispatcherPriority.Background, () => { });
                    heights.Add(w.ActualHeight);
                }
                w.Close();
            }
            catch (Exception e) { err = e; }
        });
        t.SetApartmentState(ApartmentState.STA); t.Start(); Assert.True(t.Join(TimeSpan.FromSeconds(30)));
        Assert.Null(err);
        for (var i = 1; i < heights.Count; i++) Assert.True(heights[i] > heights[i - 1] + 20, $"height after point {i} = {heights[i]} did not grow from {heights[i - 1]}");
    }
}

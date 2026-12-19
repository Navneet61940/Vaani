// Screen spec types (port of the validateSpec output shape, the original screen-explain design lines 63-94).
// Every anchor is the id of a ScreenItem of the context (grounded). Invented anchors are dropped and COUNTED, never moved.
namespace VAANI.Brain.Screen;

public static class ScreenSpecTypes
{
    public const string Note = "note", Highlight = "highlight", Step = "step", Arrow = "arrow", Diagram = "diagram";
    /// <summary>JS ITEM_TYPES (screen-explain.mjs line 11).</summary>
    public static readonly IReadOnlyList<string> All = new[] { Note, Highlight, Step, Arrow, Diagram };
}

public abstract record ScreenSpecItem
{
    public abstract string Type { get; }
}

/// <summary>Anchor null = a general note about the whole window. Text max 200.</summary>
public sealed record SpecNote(string? Anchor, string Text) : ScreenSpecItem { public override string Type => ScreenSpecTypes.Note; }
public sealed record SpecHighlight(string Anchor) : ScreenSpecItem { public override string Type => ScreenSpecTypes.Highlight; }
/// <summary>Steps are numbered in the order given. Text max 100, anchor required.</summary>
public sealed record SpecStep(string Anchor, string Text) : ScreenSpecItem { public override string Type => ScreenSpecTypes.Step; }
public sealed record SpecArrow(string From, string To, string Label) : ScreenSpecItem { public override string Type => ScreenSpecTypes.Arrow; }
public sealed record DiagramNode(string Id, string Label);
public sealed record DiagramEdge(string From, string To, string Label);
public sealed record SpecDiagram(string Title, IReadOnlyList<DiagramNode> Nodes, IReadOnlyList<DiagramEdge> Edges) : ScreenSpecItem { public override string Type => ScreenSpecTypes.Diagram; }

/// <summary>JS spec: { title, spoken, items, lang, langMismatch } (langMismatch = number of texts not in the language asked).</summary>
public sealed record ScreenSpec(string Title, string Spoken, IReadOnlyList<ScreenSpecItem> Items, ScreenLang Lang, int LangMismatch);

/// <summary>JS dropped[] entry: { type, why }.</summary>
public sealed record DroppedItem(string Type, string Why);

/// <summary>JS { spec, dropped }. <see cref="Dropped"/> counts invented / unusable items.</summary>
public sealed record SpecValidation(ScreenSpec Spec, IReadOnlyList<DroppedItem> DroppedItems)
{
    public int Dropped => DroppedItems.Count;
    /// <summary>True when no item is anchored to the screen (the caller must say so honestly, JS NO_GROUNDED_ITEMS).</summary>
    public bool IsEmpty => Spec.Items.Count == 0;
}

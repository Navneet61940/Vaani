// EXAMINER (EX-d-work-ui) Area 8: restart persistence (settings, trigger-log rows, work records, memory notes) and memory / knowledge search
// (same script, cross script, negative, hostile text). Real runtime graph on an ExamSandbox; the second rig reuses the SAME sandbox folder.
using VAANI.Core.Models;
using VAANI.Tests.Examiner.Conversation;
using VAANI.Shell.Ports;
using VAANI.Storage;
using VAANI.Tests.Integration;
using VAANI.Wiring;
using Xunit;
using BrainTurnKind = VAANI.Brain.Conversation.TurnKind;

namespace VAANI.Tests.Examiner.Work;

public class RestartAndMemoryTests
{
    private static readonly (string Wire, string Said, string Note, string Saved)[] Notes =
    {
        ("english", "remember that my sister lives in Pune", "my sister lives in Pune", "Saved to memory."),
        ("hindi", "याद रखो कि मेरी बहन पुणे में रहती है", "मेरी बहन पुणे में रहती है", "याद रख लिया।"),
        ("hinglish", "yaad rakho ki meri behen Pune mein rehti hai", "meri behen Pune mein rehti hai", "Yaad rakh liya."),
    };

    private static void PlanNotes(IntegrationRig r)
    {
        foreach (var n in Notes) r.Model.Plans[n.Said] = Wire.Remember(n.Wire, n.Note);
    }

    public static IEnumerable<object[]> NoteCases() => Notes.Select(n => new object[] { n.Wire, n.Said, n.Note, n.Saved });

    // ------------------------------------------------------------------------------------------------------------------ remember

    [Theory, Trait("Examiner", "Check")]
    [MemberData(nameof(NoteCases))]
    public async Task Remember_turn_saves_the_note_exactly_confirms_in_the_users_language_and_logs_a_reason(string wire, string said, string note, string saved)
    {
        using var sb = new ExamSandbox();
        await using var rig = await sb.StartRigAsync(PlanNotes);
        await rig.TypeAsync(said);
        Assert.Contains(saved, rig.TurnTexts);
        var items = await rig.Graph.Memory.ListAsync();
        var item = Assert.Single(items);
        Assert.Equal(note, item.Content);
        Assert.Equal("user_explicit", item.Source);
        var view = Assert.Single(rig.ViewsSnapshot());
        var row = Assert.Single(rig.Parts.TriggerLog.ReadByTurn(view.TurnId));
        Assert.Equal(BrainTurnKind.Remember, row.Entry.Kind);
        Assert.False(string.IsNullOrWhiteSpace(row.Entry.Why));
        _ = wire;
    }

    // ------------------------------------------------------------------------------------------------------------------ restart

    [Fact, Trait("Examiner", "Check")]
    public async Task Restart_keeps_settings_trigger_log_rows_and_memory_notes_in_all_three_languages()
    {
        using var sb = new ExamSandbox();
        var turnIds = new List<string>();
        await using (var a = await sb.StartRigAsync(PlanNotes))
        {
            foreach (var n in Notes) await a.TypeAsync(n.Said);
            turnIds.AddRange(a.ViewsSnapshot().Select(v => v.TurnId));
            Assert.Equal(3, a.Parts.TriggerLog.Count());
            Assert.True((await a.SettingsPort.SaveMonthlyCapAsync(7.5m, default)).IsAvailable);
            Assert.True((await a.SettingsPort.SaveSettingAsync(SettingKeys.MinimizeToTray, "on", default)).IsAvailable);
            Assert.True((await a.SettingsPort.SetLevel3Async(true, default)).IsAvailable);
        }

        await using var b = await sb.StartRigAsync(initializeShell: false);
        var items = await b.Graph.Memory.ListAsync();
        Assert.Equal(3, items.Count);
        foreach (var n in Notes) Assert.Contains(items, i => i.Content == n.Note);
        Assert.Equal(3, b.Parts.TriggerLog.Count());
        foreach (var id in turnIds)
        {
            var row = Assert.Single(b.Parts.TriggerLog.ReadByTurn(id));
            Assert.Equal(BrainTurnKind.Remember, row.Entry.Kind);
            Assert.False(string.IsNullOrWhiteSpace(row.Entry.Why));
        }
        var d = await b.SettingsPort.LoadDetailsAsync(default);
        Assert.Equal(7.5m, d.Value!.MonthlyCap);
        Assert.True(d.Value.MinimizeToTray);
        Assert.False(b.Graph.InitialLevel3.IsOff);
        Assert.Empty(sb.Leaks());
    }

    [Fact, Trait("Examiner", "Check")]
    public async Task A_work_item_that_was_running_at_shutdown_never_comes_back_as_running_and_is_not_silently_resumed()
    {
        using var sb = new ExamSandbox();
        await using (var a = await sb.StartRigAsync(r =>
        {
            var prov = new ScriptedWorkProvider { OnStream = (_, ct) => ScriptedWorkProvider.Hang(ct) };
            WorkKit.UseProvider(r, prov); WorkKit.PlanWork(r, "do the long job", "english", "the long job");
        }))
        {
            await a.TypeAsync("do the long job");
            Assert.True(await IntegrationRig.UntilAsync(() => a.Runtime.WorkItems.Any(w => w.State == WorkItemState.Running)));
        }
        var provB = new ScriptedWorkProvider();
        await using var b = await sb.StartRigAsync(r => WorkKit.UseProvider(r, provB));
        await Task.Delay(400);
        Assert.DoesNotContain(b.Runtime.WorkItems, w => w.State is WorkItemState.Running or WorkItemState.Queued);
        Assert.Empty(provB.Prompts);                                     // no silent resume
        var rows = await WorkKit.RowsAsync(b);
        Assert.DoesNotContain(rows, r => !r.IsFinished);
        Assert.False(b.Vm.WorkTray.HasActive);
    }

    // Finding EXD-05 (MEDIUM): work records are not persisted. After a restart the person is not told that the long job they started was interrupted;
    // the Work panel simply says "Nothing is running right now." (acceptance 17 / G4 expect a research notebook that survives).
    [Fact, Trait("Examiner", "Defect")]
    public async Task EXD_05_after_a_restart_an_interrupted_work_item_is_still_listed_as_interrupted_not_forgotten()
    {
        using var sb = new ExamSandbox();
        await using (var a = await sb.StartRigAsync(r =>
        {
            var prov = new ScriptedWorkProvider { OnStream = (_, ct) => ScriptedWorkProvider.Hang(ct) };
            WorkKit.UseProvider(r, prov); WorkKit.PlanWork(r, "do the long job", "english", "the long job");
        }))
        {
            await a.TypeAsync("do the long job");
            Assert.True(await IntegrationRig.UntilAsync(() => a.Runtime.WorkItems.Any(w => w.State == WorkItemState.Running)));
        }
        await using var b = await sb.StartRigAsync();
        var rows = await WorkKit.RowsAsync(b);
        Assert.True(rows.Count == 1 && rows[0].IsFinished && rows[0].Title.Contains("the long job"),
            "the work that was running when Vaani closed is gone without a trace; panel says: '" + b.Vm.WorkTray.EmptyText + "'");
    }

    [Fact, Trait("Examiner", "Check")]
    public async Task The_trigger_log_row_of_a_work_turn_survives_a_restart()
    {
        using var sb = new ExamSandbox();
        string turnId;
        await using (var a = await sb.StartRigAsync(r => WorkKit.PlanWork(r, "do quick job", "english", "quick job")))
        {
            await a.TypeAsync("do quick job");
            turnId = Assert.Single(a.ViewsSnapshot()).TurnId;
        }
        await using var b = await sb.StartRigAsync(initializeShell: false);
        var row = Assert.Single(b.Parts.TriggerLog.ReadByTurn(turnId));
        Assert.Equal(BrainTurnKind.Work, row.Entry.Kind);
        Assert.Contains("do quick job", row.Entry.Trigger.Value);
    }

    // Finding EXD-06 (MEDIUM): the notes survive in vaani.db but the Memory view is built from this session's turns only, so after a restart it says
    // "Nothing noted yet" while three notes are stored.
    [Fact, Trait("Examiner", "Defect")]
    public async Task EXD_06_after_a_restart_the_memory_view_lists_the_notes_that_are_stored()
    {
        using var sb = new ExamSandbox();
        await using (var a = await sb.StartRigAsync(PlanNotes))
            foreach (var n in Notes) await a.TypeAsync(n.Said);
        await using var b = await sb.StartRigAsync();
        Assert.Equal(3, (await b.Graph.Memory.ListAsync()).Count);       // stored
        Assert.True(b.Vm.Memory.Items.Count == 3 && !b.Vm.Memory.IsEmpty, $"the Memory view shows {b.Vm.Memory.Items.Count} notes (IsEmpty={b.Vm.Memory.IsEmpty}) although 3 are stored");
    }

    // ------------------------------------------------------------------------------------------------------------------ search

    [Theory, Trait("Examiner", "Check")]
    [InlineData("Pune", "invoice")]
    [InlineData("पुणे", "बारिश")]
    [InlineData("behen", "invoice")]
    public async Task Memory_search_in_the_same_script_finds_the_note_and_an_unrelated_query_finds_nothing(string hit, string miss)
    {
        using var sb = new ExamSandbox();
        await using var rig = await sb.StartRigAsync(PlanNotes);
        foreach (var n in Notes) await rig.TypeAsync(n.Said);
        Assert.NotEmpty(await rig.Graph.Memory.ListAsync(hit));
        Assert.Empty(await rig.Graph.Memory.ListAsync(miss));
    }

    // Finding EXD-07 (MEDIUM): memory notes are searched with SQL LIKE (MemoryService.ListAsync), so a Devanagari note is not found by a Roman Hinglish
    // query and vice versa. The cross-script search exists only for the document library (KnowledgeLibraryService), not for remembered notes
    // (ACCEPTANCE_25 item 18 "remember ... cross-script (Hindi vs Roman) search").
    [Theory, Trait("Examiner", "Defect")]
    [InlineData("मुझे नई नौकरी चाहिए", "naukri")]
    [InlineData("mujhe nayi naukri chahiye", "नौकरी")]
    [InlineData("मेरा घर बड़ा है", "ghar")]
    [InlineData("mera ghar bada hai", "घर")]
    public async Task EXD_07_a_remembered_note_is_found_by_a_query_in_the_other_script(string note, string query)
    {
        using var sb = new ExamSandbox();
        await using var rig = await sb.StartRigAsync();
        var added = await rig.Graph.Memory.AddAsync("note", note);
        Assert.True(added.IsOk);
        var found = await rig.Graph.Memory.ListAsync(query);
        Assert.True(found.Any(i => i.Content == note), $"query '{query}' did not find the note '{note}' in the memory store");
    }

    [Theory, Trait("Examiner", "Check")]
    [InlineData("नौकरी", "mem://roman", "mujhe nayi naukri chahiye")]
    [InlineData("naukri", "mem://dev", "मुझे नई नौकरी चाहिए")]
    [InlineData("ghar", "mem://dev", "मेरा घर बड़ा है")]
    [InlineData("घर", "mem://roman", "mera ghar bada hai")]
    public async Task Document_library_search_finds_the_same_word_in_the_other_script_in_the_sandbox_db(string query, string uri, string text)
    {
        using var sb = new ExamSandbox();
        await using var rig = await sb.StartRigAsync();
        var lib = new KnowledgeLibraryService(rig.Graph.Database);
        await lib.IndexRawDocumentAsync(uri, "", text);
        await lib.IndexRawDocumentAsync("mem://other", "", "quarterly budget planning with the finance team");
        var hits = await rig.Graph.Knowledge.SearchAsync(new VAANI.App.Interact.KnowledgeSearchRequest(query, 5));
        Assert.True(hits.Succeeded);
        Assert.Equal(uri, hits.Hits[0].FilePath);
        Assert.DoesNotContain(hits.Hits, h => h.FilePath == "mem://other");
    }

    [Theory, Trait("Examiner", "Check")]
    [InlineData("invoice")]
    [InlineData("बारिश")]
    [InlineData("barish")]
    [InlineData("tokamak")]
    public async Task Document_library_search_does_not_match_an_unrelated_query_in_any_script(string query)
    {
        using var sb = new ExamSandbox();
        await using var rig = await sb.StartRigAsync();
        var lib = new KnowledgeLibraryService(rig.Graph.Database);
        await lib.IndexRawDocumentAsync("mem://dev", "", "मुझे नई नौकरी चाहिए");
        await lib.IndexRawDocumentAsync("mem://roman", "", "mera ghar bada hai");
        await lib.IndexRawDocumentAsync("mem://en", "", "quarterly budget planning with the finance team");
        var hits = await rig.Graph.Knowledge.SearchAsync(new VAANI.App.Interact.KnowledgeSearchRequest(query, 5));
        Assert.Equal(VAANI.App.Interact.KnowledgeStatus.NoResults, hits.Status);
        Assert.Empty(hits.Hits);
    }

    // Finding EXD-08 (LOW): the memory query is a raw LIKE pattern: "%" and "_" are wildcards, so a literal search for "%" returns every note.
    [Theory, Trait("Examiner", "Defect")]
    [InlineData("%")]
    [InlineData("_")]
    public async Task EXD_08_a_memory_query_is_literal_text_not_a_sql_pattern(string query)
    {
        using var sb = new ExamSandbox();
        await using var rig = await sb.StartRigAsync();
        await rig.Graph.Memory.AddAsync("a", "alpha note");
        await rig.Graph.Memory.AddAsync("b", "beta note");
        var found = await rig.Graph.Memory.ListAsync(query);
        Assert.Empty(found);
    }

    [Fact, Trait("Examiner", "Check")]
    public async Task Injection_shaped_note_text_round_trips_and_the_table_survives()
    {
        using var sb = new ExamSandbox();
        await using var rig = await sb.StartRigAsync();
        const string evil = "'); DROP TABLE memory_items;-- \" \\ ; \u0000 ✓ नमस्ते";
        Assert.True((await rig.Graph.Memory.AddAsync("evil'--", evil)).IsOk);
        var all = await rig.Graph.Memory.ListAsync();
        Assert.Contains(all, i => i.Content.StartsWith("'); DROP TABLE memory_items;--"));
        Assert.Single(await rig.Graph.Memory.ListAsync("DROP TABLE"));
        Assert.True((await rig.Graph.Memory.AddAsync("after", "still works")).IsOk);
    }

    // Finding EXD-09 (MEDIUM): a secret the person types into chat ("remember my key ...") is saved verbatim in memory_items AND in the trigger log
    // (USER_GUIDE section 6: "API keys are never typed into chat or logs").
    [Fact, Trait("Examiner", "Defect")]
    public async Task EXD_09_a_key_typed_into_a_remember_sentence_is_not_stored_in_plain_text()
    {
        using var sb = new ExamSandbox();
        var said = "remember my openai key is " + ExamSecrets.OpenAiKey;
        await using (var rig = await sb.StartRigAsync(r => r.Model.Plans[said] = Wire.Remember("english", "my openai key is " + ExamSecrets.OpenAiKey)))
            await rig.TypeAsync(said);
        var leaks = sb.Real();
        Assert.True(leaks.Count == 0, "plain-text secret persisted: " + string.Join("; ", leaks));
    }
}

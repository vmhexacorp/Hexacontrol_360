using HexaControl.Core;
using HexaControl.Infrastructure;

namespace HexaControl.Core.Tests;

public class ChangeRequestTests
{
    private static readonly SeedData Seed = SeedLoader.Load(FindSeed());
    private static readonly AdvisorEngine Engine = new(Seed.Catalogue);

    private static string FindSeed()
    {
        var d = new DirectoryInfo(AppContext.BaseDirectory);
        while (d is not null && !Directory.Exists(Path.Combine(d.FullName, "data", "seed"))) d = d.Parent;
        return Path.Combine(d!.FullName, "data", "seed");
    }

    private sealed class ListAudit : IAuditStore
    {
        public readonly List<AuditEvent> Events = [];
        public void Append(AuditEvent e) => Events.Add(e);
        public IReadOnlyList<AuditEvent> List() => Events;
        public void ClearForDemoReset() => Events.Clear();
    }

    private const string Alice = "oid-alice", Bob = "oid-bob";

    private static (ChangeRequestService Svc, ListAudit Audit, InMemoryChangeRequestStore Store) Build(bool selfApproval = false, int maxPending = 5)
    {
        var audit = new ListAudit();
        var store = new InMemoryChangeRequestStore();
        var demo = new DemoService(Seed, Engine, audit, TimeProvider.System);
        return (new ChangeRequestService(demo, audit, store, new ChangeRequestOptions { AllowSelfApproval = selfApproval, MaxPendingPerUser = maxPending }, TimeProvider.System), audit, store);
    }

    private static SubmitChangeRequest Submit(string sid = "PA-01", string scope = "finance", string mode = "audit-warn-block", string? note = "Pilot for Finance") =>
        new(sid, scope, mode, note);

    [Fact]
    public async Task Package_is_rebuilt_on_the_server_from_the_catalogue_and_hashed()
    {
        var (svc, audit, _) = Build();
        var cr = await svc.SubmitAsync(Alice, "Alice", Submit(), default);

        Assert.Equal(ChangeStatus.Pending, cr.Status);
        Assert.StartsWith("CR-", cr.Id);
        Assert.Equal("PA-01", cr.Package.ScenarioId);
        Assert.Equal(Engine.Draft(new AdvisorRequest("PA-01", null, "finance", "audit-warn-block")).Name, cr.Package.Name);   // from the engine, not the client
        Assert.Equal(ChangeRequestService.HashOf(cr.Package), cr.PackageHash);
        Assert.NotEmpty(cr.Package.Evidence);
        Assert.Contains("no enforcement", cr.Package.Rollback);
        Assert.Equal("submitted", Assert.Single(audit.Events).Decision);
    }

    [Theory]
    [InlineData("", "finance", "audit-warn-block")]
    [InlineData("NOPE-9", "finance", "audit-warn-block")]
    [InlineData("PA-01", "nobody", "audit-warn-block")]
    [InlineData("PA-01", "finance", "no-such-mode")]
    public async Task Unknown_scenario_scope_or_mode_is_a_bad_request(string sid, string scope, string mode)
    {
        var (svc, audit, store) = Build();
        await Assert.ThrowsAsync<ArgumentException>(() => svc.SubmitAsync(Alice, "Alice", new(sid, scope, mode, null), default));
        Assert.Empty(audit.Events);
        Assert.Empty(store.List());
    }

    [Fact]
    public async Task Note_is_bounded_and_control_characters_are_removed()
    {
        var (svc, _, _) = Build();
        await Assert.ThrowsAsync<ArgumentException>(() => svc.SubmitAsync(Alice, "Alice", Submit(note: new string('x', 501)), default));
        var cr = await svc.SubmitAsync(Alice, "Alice", Submit(note: "ok\u0000\u0007 note"), default);
        Assert.DoesNotContain('\u0000', cr.Note);
        Assert.DoesNotContain('\u0007', cr.Note);
    }

    [Fact]
    public async Task Resubmitting_the_same_pending_plan_returns_the_same_request()
    {
        var (svc, audit, store) = Build();
        var a = await svc.SubmitAsync(Alice, "Alice", Submit(), default);
        var b = await svc.SubmitAsync(Alice, "Alice", Submit(), default);
        Assert.Equal(a.Id, b.Id);
        Assert.Single(store.List());
        Assert.Single(audit.Events);
    }

    [Fact]
    public async Task A_user_cannot_pile_up_unlimited_pending_requests()
    {
        var (svc, _, _) = Build(maxPending: 2);
        await svc.SubmitAsync(Alice, "Alice", Submit(scope: "finance"), default);
        await svc.SubmitAsync(Alice, "Alice", Submit(scope: "pilot"), default);
        await Assert.ThrowsAsync<ChangeConflictException>(() => svc.SubmitAsync(Alice, "Alice", Submit(scope: "all"), default));
        await svc.SubmitAsync(Bob, "Bob", Submit(scope: "all"), default);   // the cap is per user
    }

    [Fact]
    public async Task The_requester_cannot_decide_their_own_request_but_someone_else_can()
    {
        var (svc, audit, _) = Build();
        var cr = await svc.SubmitAsync(Alice, "Alice", Submit(), default);

        Assert.Throws<ChangeForbiddenException>(() => svc.Decide(Alice, "Alice", cr.Id, new("approve", "")));
        Assert.True(svc.Get(Alice, cr.Id).IsMine);
        Assert.False(svc.Get(Alice, cr.Id).CanDecide);
        Assert.True(svc.Get(Bob, cr.Id).CanDecide);

        var r = svc.Decide(Bob, "Bob", cr.Id, new("approve", "Looks right for a pilot"));
        Assert.Equal(ChangeStatus.Approved, r.Request.Status);
        Assert.False(r.ProductionChange);                               // an approval never changes a tenant
        Assert.Equal(Bob, r.Request.DecidedByOid);
        Assert.Equal(["submitted", "approve"], audit.Events.Select(e => e.Decision));
        Assert.Contains(cr.PackageHash[..12], audit.Events[^1].Outcome);   // the audit says exactly which package was approved
    }

    [Fact]
    public async Task Self_approval_works_only_when_explicitly_allowed()
    {
        var (svc, _, _) = Build(selfApproval: true);
        var cr = await svc.SubmitAsync(Alice, "Alice", Submit(), default);
        Assert.True(svc.Get(Alice, cr.Id).CanDecide);
        Assert.Equal(ChangeStatus.Approved, svc.Decide(Alice, "Alice", cr.Id, new("approve", "")).Request.Status);
    }

    [Fact]
    public async Task A_decided_request_cannot_be_decided_or_withdrawn_again()
    {
        var (svc, _, _) = Build();
        var cr = await svc.SubmitAsync(Alice, "Alice", Submit(), default);
        svc.Decide(Bob, "Bob", cr.Id, new("approve", ""));
        Assert.Throws<ChangeConflictException>(() => svc.Decide(Bob, "Bob", cr.Id, new("request-change", "changed my mind please")));
        Assert.Throws<ChangeConflictException>(() => svc.Withdraw(Alice, "Alice", cr.Id));
    }

    [Theory]
    [InlineData("maybe", "")]
    [InlineData(null, "")]
    [InlineData("request-change", "")]
    [InlineData("request-change", "no")]
    [InlineData("approve", "xxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxx")]
    public async Task Decisions_are_validated(string? decision, string comment)
    {
        var (svc, audit, _) = Build();
        var cr = await svc.SubmitAsync(Alice, "Alice", Submit(), default);
        Assert.Throws<ArgumentException>(() => svc.Decide(Bob, "Bob", cr.Id, new(decision, comment)));
        Assert.Equal(ChangeStatus.Pending, svc.Get(Bob, cr.Id).Request.Status);
        Assert.Single(audit.Events);   // nothing recorded for a refused decision
    }

    [Fact]
    public async Task Only_the_requester_can_withdraw_and_it_is_audited()
    {
        var (svc, audit, _) = Build();
        var cr = await svc.SubmitAsync(Alice, "Alice", Submit(), default);
        Assert.Throws<ChangeForbiddenException>(() => svc.Withdraw(Bob, "Bob", cr.Id));
        Assert.Equal(ChangeStatus.Withdrawn, svc.Withdraw(Alice, "Alice", cr.Id).Status);
        Assert.Equal("withdrawn", audit.Events[^1].Decision);
        Assert.Throws<ChangeConflictException>(() => svc.Decide(Bob, "Bob", cr.Id, new("approve", "")));   // a withdrawn request is closed
    }

    [Fact]
    public void Unknown_request_ids_are_not_found()
    {
        var (svc, _, _) = Build();
        Assert.Throws<KeyNotFoundException>(() => svc.Get(Alice, "CR-NOPE"));
        Assert.Throws<KeyNotFoundException>(() => svc.Decide(Bob, "Bob", "CR-NOPE", new("approve", "")));
        Assert.Throws<KeyNotFoundException>(() => svc.Withdraw(Alice, "Alice", "CR-NOPE"));
    }

    [Fact]
    public async Task A_package_changed_after_submission_cannot_be_approved()
    {
        var (svc, audit, store) = Build();
        var cr = await svc.SubmitAsync(Alice, "Alice", Submit(), default);
        // someone edits the stored request: weaker rollback text, same recorded hash
        store.Append(cr with { Package = cr.Package with { Rollback = "Do nothing." } });

        Assert.Throws<ChangeConflictException>(() => svc.Decide(Bob, "Bob", cr.Id, new("approve", "")));
        Assert.Equal("integrity-failure", audit.Events[^1].Decision);
        Assert.Equal(ChangeStatus.Pending, store.Get(cr.Id)!.Status);
    }

    // ---- audit hash chain ----

    private static string TempFile() => Path.Combine(Path.GetTempPath(), $"hc-audit-{Guid.NewGuid():N}.jsonl");

    private static AuditEvent Ev(int n) => new($"id{n}", DateTimeOffset.UtcNow.AddSeconds(n), "oid", "User", "CR-1", "submitted", $"c{n}", "o");

    [Fact]
    public void Audit_chain_verifies_and_detects_an_edited_event()
    {
        var path = TempFile();
        var store = new JsonLinesAuditStore(path);
        for (var i = 0; i < 4; i++) store.Append(Ev(i));
        Assert.True(store.Verify().Ok);
        Assert.Equal(4, store.Verify().Checked);

        var lines = File.ReadAllLines(path);
        lines[1] = lines[1].Replace("\"c1\"", "\"edited\"");
        File.WriteAllLines(path, lines);

        var v = store.Verify();
        Assert.False(v.Ok);
        Assert.Equal(1, v.BrokenAtIndex);
    }

    [Fact]
    public void Audit_chain_detects_a_removed_event_in_the_middle()
    {
        var path = TempFile();
        var store = new JsonLinesAuditStore(path);
        for (var i = 0; i < 4; i++) store.Append(Ev(i));
        File.WriteAllLines(path, File.ReadAllLines(path).Where((_, i) => i != 1));

        var v = store.Verify();
        Assert.False(v.Ok);
        Assert.Equal(1, v.BrokenAtIndex);   // the event after the gap no longer links to its predecessor
    }

    [Fact]
    public void Audit_chain_tolerates_events_written_before_chaining_existed()
    {
        var path = TempFile();
        File.WriteAllText(path, System.Text.Json.JsonSerializer.Serialize(Ev(0), new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web)) + Environment.NewLine);
        var store = new JsonLinesAuditStore(path);
        store.Append(Ev(1));
        store.Append(Ev(2));
        Assert.True(store.Verify().Ok);
        Assert.Equal(3, store.List().Count);
    }

    [Fact]
    public void An_empty_audit_trail_verifies()
    {
        var v = new JsonLinesAuditStore(TempFile()).Verify();
        Assert.True(v.Ok);
        Assert.Equal(0, v.Checked);
    }
}

// Copyright (c) 2026 Zion Sati and NetWasm contributors (https://github.com/zion-sati/NetWasm).
// SPDX-License-Identifier: LicenseRef-NetWasm-Community-1.0

using NetWasm.Compiler.Analysis;

namespace NetWasm.Compiler.Tests.Analysis;

// What a recorder answers from the facts its reducers record, and what it is held to.
public sealed class ProgramFactRecorderTests
{
    // With nothing recorded every query stays true and no call keeps a request.
    [Fact]
    public void ARecorderWithNothingRecordedAnswersEveryQueryTrue()
    {
        var answers = new ProgramFactRecorder(null).Answers;

        Assert.True(answers.OwnershipObserved);
        Assert.True(answers.ContextsMayChange);
        Assert.Empty(answers.DirectVirtualCallers);
    }

    // A folded query answers false, a context change answered true keeps the query true whatever else folded it, and
    // each kept request names its caller.
    [Fact]
    public void ARecorderAnswersWhatItsReducersRecorded()
    {
        var folded = new ProgramFactRecorder(null);
        folded.Record(new MonitorOwnershipFolded());
        folded.Record(new ContextChangeAnswered(MayChange: false));
        folded.Record(new DirectRequestKept("A::Run"));
        folded.Record(new DirectRequestKept("B::Run"));
        var kept = new ProgramFactRecorder(null);
        kept.Record(new ContextChangeAnswered(MayChange: false));
        kept.Record(new ContextChangeAnswered(MayChange: true));

        Assert.False(folded.Answers.OwnershipObserved);
        Assert.False(folded.Answers.ContextsMayChange);
        Assert.Equal(["A::Run", "B::Run"], folded.Answers.DirectVirtualCallers.Order(StringComparer.Ordinal));
        Assert.True(kept.Answers.ContextsMayChange);
    }

    // A fact no reducer records is refused, and so is none; the recorder still answers afterwards.
    [Fact]
    public void ARecorderRefusesAFactItDoesNotKnow()
    {
        var recorder = new ProgramFactRecorder(null);

        Assert.Equal("fact", Assert.Throws<ArgumentException>(() => recorder.Record(new UnknownFact())).ParamName);
        Assert.Throws<ArgumentNullException>(() => recorder.Record(null!));
        Assert.True(recorder.Answers.OwnershipObserved);
    }

    // The factory's recorder is held to the answers it was given.
    [Fact]
    public void TheFactoryCreatesARecorderHeldToTheGivenAnswers()
    {
        var held = new ProgramFactAnswers(OwnershipObserved: false, ContextsMayChange: true, ["A::Run"]);

        Assert.Same(held, new ProgramFactRecorderFactory().Create(held).Held);
        Assert.Null(new ProgramFactRecorderFactory().Create(null).Held);
    }

    private sealed record UnknownFact : ProgramFact;
}

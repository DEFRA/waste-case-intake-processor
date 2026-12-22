using System.Text.Json;
using WasteCaseIntakeProcessor.Intake;
using WasteCaseIntakeProcessor.Services.CaseManagement;
using WasteCaseIntakeProcessor.Services.WasteObligations;
using WasteCaseIntakeProcessor.Staging;

namespace WasteCaseIntakeProcessor.CsocImport;

/// <summary>Works out the case a compliance declaration becomes, or why it can't become one.</summary>
public static class DeclarationCase
{
    /// <summary>
    /// The one staged case for the declaration, read by the run: pending, with Case Management's request exactly as
    /// the client would send it and its decision notes in order. A declaration cancelled after it was accepted starts in
    /// <c>CANCELLED_AFTER_REOPEN</c> with two notes: the acceptance, then the cancellation. If it can't be built, an
    /// invalid case with the first reason.
    /// </summary>
    public static IReadOnlyList<StagedCaseWrite> For(ComplianceDeclaration declaration, string runId)
    {
        try
        {
            var request = CsocCaseIntakeMapper.MapForImport(declaration);
            if (CsocCaseIntakeMapper.IsCancelledAfterAcceptance(declaration))
            {
                var acceptanceNote = DecisionNote.ForAcceptance(declaration);
                var cancellationNote = DecisionNote.For(declaration)!;

                return [Pending(declaration, runId, request, [acceptanceNote, cancellationNote])];
            }

            var note = DecisionNote.For(declaration);
            return [Pending(declaration, runId, request, note is null ? [] : [note])];
        }
        catch (IntakeEventProcessingException exception)
        {
            return
            [
                Staged(declaration, runId, CsocCaseIntakeMapper.CaseType) with
                {
                    InvalidReason = exception.Reason,
                },
            ];
        }
    }

    private static StagedCaseWrite Pending(
        ComplianceDeclaration declaration,
        string runId,
        CaseIntakeRequest request,
        IReadOnlyList<string> notes
    )
    {
        var body = JsonSerializer.SerializeToElement(request, CaseManagementClient.JsonOptions);

        return Staged(declaration, runId, request.CaseType) with
        {
            State = request.InitialState,
            Request = StagedPayload.FromJson(body),
            DecisionNotes = notes,
        };
    }

    private static StagedCaseWrite Staged(ComplianceDeclaration declaration, string runId, string caseType) =>
        new(
            caseType,
            declaration.Id,
            declaration.Version,
            InvalidReason: null,
            State: null,
            Request: null,
            DecisionNotes: [],
            RunId: runId
        );
}

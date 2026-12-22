using System.Text.Json;
using WasteCaseIntakeProcessor.Intake;
using WasteCaseIntakeProcessor.Services.CaseManagement;
using WasteCaseIntakeProcessor.Services.WasteObligations;
using WasteCaseIntakeProcessor.Staging;

namespace WasteCaseIntakeProcessor.CsocImport;

/// <summary>Works out the cases a compliance declaration becomes, or why it can't become one.</summary>
public static class DeclarationCase
{
    /// <summary>
    /// The staged cases for the declaration, read by the run: pending, each with Case Management's request exactly as
    /// the client would send it and its decision notes in order. One case, or two for a declaration cancelled after it
    /// was accepted (an accepted <c>CSoC</c> case and a cancelled case of the new type). If any can't be built, one
    /// invalid <c>CSoC</c> case with the first reason.
    /// </summary>
    public static IReadOnlyList<StagedCaseWrite> For(ComplianceDeclaration declaration, string runId)
    {
        try
        {
            if (CsocCaseIntakeMapper.IsCancelledAfterAcceptance(declaration))
            {
                var (accepted, cancelled) = CsocCaseIntakeMapper.MapCancelledAfterAcceptanceForImport(declaration);
                var acceptanceNote = DecisionNote.ForAcceptance(declaration);
                var cancellationNote = DecisionNote.For(declaration);

                return
                [
                    Pending(declaration, runId, accepted, acceptanceNote),
                    Pending(declaration, runId, cancelled, cancellationNote),
                ];
            }

            var request = CsocCaseIntakeMapper.MapForImport(declaration);
            return [Pending(declaration, runId, request, DecisionNote.For(declaration))];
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
        string? note
    )
    {
        var body = JsonSerializer.SerializeToElement(request, CaseManagementClient.JsonOptions);

        return Staged(declaration, runId, request.CaseType) with
        {
            State = request.InitialState,
            Request = StagedPayload.FromJson(body),
            DecisionNotes = note is null ? [] : [note],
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

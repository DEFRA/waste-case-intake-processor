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
    /// The staged case for the declaration, read by the run: pending, with Case Management's request exactly as the
    /// client would send it and the decision note if any; or invalid, with the first reason it can't be created.
    /// </summary>
    public static StagedCaseWrite For(ComplianceDeclaration declaration, string runId)
    {
        try
        {
            var request = CsocCaseIntakeMapper.MapForImport(declaration);
            var note = DecisionNote.For(declaration);
            var body = JsonSerializer.SerializeToElement(request, CaseManagementClient.JsonOptions);

            return Staged(declaration, runId) with
            {
                State = request.InitialState,
                Request = StagedPayload.FromJson(body),
                DecisionNote = note,
            };
        }
        catch (IntakeEventProcessingException exception)
        {
            return Staged(declaration, runId) with { InvalidReason = exception.Reason };
        }
    }

    private static StagedCaseWrite Staged(ComplianceDeclaration declaration, string runId) =>
        new(
            CsocCaseIntakeMapper.CaseType,
            declaration.Id,
            declaration.Version,
            InvalidReason: null,
            State: null,
            Request: null,
            DecisionNote: null,
            RunId: runId
        );
}

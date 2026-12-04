using WasteCaseIntakeProcessor.CsocImport;
using WasteCaseIntakeProcessor.Services.WasteObligations;

namespace WasteCaseIntakeProcessor.Test.CsocImport;

public class DeclarationTalliesTests
{
    [Fact]
    public void Snapshot_counts_every_declaration_once_per_dimension_by_value()
    {
        var tallies = new DeclarationTallies();

        tallies.Add(Declaration("Submitted", 2026, "DirectProducer", "England", "Environment Agency"));
        tallies.Add(Declaration("Accepted", 2026, "ComplianceScheme", "Wales", "Natural Resources Wales"));
        tallies.Add(Declaration("Accepted", 2025, "DirectProducer", "England", "Environment Agency"));

        var snapshot = tallies.Snapshot();
        Assert.Equal(
            ["country", "obligationYear", "registrationType", "regulator", "status"],
            snapshot.Keys.Order(StringComparer.Ordinal)
        );
        Assert.Equal(Counts(("Accepted", 2), ("Submitted", 1)), snapshot["status"]);
        Assert.Equal(Counts(("2025", 1), ("2026", 2)), snapshot["obligationYear"]);
        Assert.Equal(Counts(("ComplianceScheme", 1), ("DirectProducer", 2)), snapshot["registrationType"]);
        Assert.Equal(Counts(("England", 2), ("Wales", 1)), snapshot["country"]);
        Assert.Equal(Counts(("Environment Agency", 2), ("Natural Resources Wales", 1)), snapshot["regulator"]);
    }

    [Fact]
    public void Snapshot_counts_missing_values_as_missing()
    {
        var tallies = new DeclarationTallies();

        tallies.Add(new ComplianceDeclaration(Id: "a", Version: 1));
        tallies.Add(Declaration(" ", null, "", null, "  "));

        var snapshot = tallies.Snapshot();
        Assert.All(snapshot.Values, counts => Assert.Equal(Counts(("missing", 2)), counts));
    }

    [Fact]
    public void Snapshot_counts_values_outside_the_known_sets_as_unknown_so_no_free_text_is_kept()
    {
        var tallies = new DeclarationTallies();

        tallies.Add(Declaration("submitted", 2026, "directProducer", "France", "Somebody's regulator"));
        tallies.Add(Declaration("Unsubmitted", 2026, "Other", "england", "Elsewhere"));

        var snapshot = tallies.Snapshot();
        Assert.Equal(Counts(("unknown", 2)), snapshot["status"]);
        Assert.Equal(Counts(("unknown", 2)), snapshot["registrationType"]);
        Assert.Equal(Counts(("unknown", 2)), snapshot["country"]);
        Assert.Equal(Counts(("unknown", 2)), snapshot["regulator"]);
    }

    [Fact]
    public void Snapshot_counts_a_known_regulator_under_its_usual_spelling_whatever_its_case_and_spaces()
    {
        var tallies = new DeclarationTallies();

        tallies.Add(
            Declaration("Submitted", 2026, "DirectProducer", "Scotland", " scottish environment protection agency ")
        );
        tallies.Add(
            Declaration("Submitted", 2026, "DirectProducer", "Scotland", "Scottish Environment Protection Agency")
        );

        Assert.Equal(Counts(("Scottish Environment Protection Agency", 2)), tallies.Snapshot()["regulator"]);
    }

    [Fact]
    public void Snapshot_is_a_copy_that_later_declarations_dont_change()
    {
        var tallies = new DeclarationTallies();
        tallies.Add(Declaration("Submitted", 2026, "DirectProducer", "England", "Environment Agency"));

        var first = tallies.Snapshot();
        tallies.Add(Declaration("Submitted", 2026, "DirectProducer", "England", "Environment Agency"));

        Assert.Equal(Counts(("Submitted", 1)), first["status"]);
        Assert.Equal(Counts(("Submitted", 2)), tallies.Snapshot()["status"]);
    }

    [Fact]
    public void Snapshot_with_nothing_read_has_every_dimension_empty()
    {
        var snapshot = new DeclarationTallies().Snapshot();

        Assert.Equal(5, snapshot.Count);
        Assert.All(snapshot.Values, Assert.Empty);
    }

    private static ComplianceDeclaration Declaration(
        string? status,
        int? obligationYear,
        string? registrationType,
        string? country,
        string? regulator
    ) =>
        new(
            Id: "65f1f6570bb08052a8a27b05",
            Version: 1,
            Status: status,
            ObligationYear: obligationYear,
            Organisation: new DeclarationOrganisation(
                RegistrationType: registrationType,
                Regulator: regulator,
                BusinessCountry: country
            )
        );

    private static Dictionary<string, int> Counts(params (string Value, int Count)[] counts) =>
        counts.ToDictionary(count => count.Value, count => count.Count, StringComparer.Ordinal);
}

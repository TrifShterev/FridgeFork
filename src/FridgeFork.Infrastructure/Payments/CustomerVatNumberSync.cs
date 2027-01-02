using System.Globalization;
using FridgeFork.Application.Abstractions.Billing;

namespace FridgeFork.Infrastructure.Payments;

/// <summary>A tax id stored on a provider customer.</summary>
/// <param name="Id">The provider's id of the entry.</param>
/// <param name="Type">The provider's type, e.g. <c>eu_vat</c>.</param>
/// <param name="Value">The number as stored there.</param>
internal sealed record CustomerTaxId(string Id, string Type, string Value);

/// <summary>The tax ids of one provider customer (Stripe: sub-objects that can be created and deleted, never edited).</summary>
internal interface ICustomerTaxIds
{
    /// <summary>Every tax id of the customer, and the marker FridgeFork left on it (null when none).</summary>
    Task<(IReadOnlyList<CustomerTaxId> TaxIds, string? Marker)> ReadAsync(CancellationToken cancellationToken);

    /// <summary>Stores the marker on the customer.</summary>
    Task WriteMarkerAsync(string marker, CancellationToken cancellationToken);

    /// <summary>
    /// Adds an <c>eu_vat</c> tax id. <paramref name="attempt"/> is the same for a repeated call of one change and different for
    /// the next change (the idempotency key), so adding a number again after it was removed is not answered from the past.
    /// </summary>
    Task CreateAsync(string value, string attempt, CancellationToken cancellationToken);

    /// <summary>Removes a tax id; one that is gone already is fine.</summary>
    Task DeleteAsync(string taxIdId, CancellationToken cancellationToken);
}

/// <summary>
/// The steps of <see cref="IPaymentGateway.SetCustomerVatNumberAsync"/>, shared by Stripe and the fake.
/// <para>
/// The customer's marker (<c>{revision}:{number},{number}</c>) names the numbers FridgeFork put there; every other
/// <c>eu_vat</c> is the customer's own. Order: marker, new number, removal of the old ones. It can stop after any step: the
/// customer never loses a number before the new one is stored, and the same call repeated finishes the job.
/// </para>
/// </summary>
internal static class CustomerVatNumberSync
{
    public const string VatType = "eu_vat";

    public static async Task<CustomerVatNumber?> ApplyAsync(ICustomerTaxIds customer, CustomerVatNumber? wanted, CancellationToken cancellationToken)
    {
        var (taxIds, markerText) = await customer.ReadAsync(cancellationToken);
        var (revision, marked) = ParseMarker(markerText);
        var current = taxIds
            .Where(t => t.Type == VatType)
            .Select(t => t with { Value = EuVatNumber.Normalize(t.Value) ?? string.Empty })
            .ToList();
        var ours = current.Where(t => marked.Contains(t.Value)).ToList();
        var shown = ours.Count > 0 ? ours[0] : current.Count > 0 ? current[0] : null;
        var before = shown is null ? null : new CustomerVatNumber(shown.Value, EnteredByCustomer: ours.Count == 0);

        var keep = wanted is null ? null : current.Find(t => t.Value == wanted.Value);
        var create = wanted is not null && keep is null;
        var markWanted = wanted is { EnteredByCustomer: false };
        if (create || (markWanted && !marked.Contains(wanted!.Value)))
        {
            marked = [.. ours.Select(t => t.Value)];
            if (markWanted)
            {
                marked.Add(wanted!.Value);
            }

            revision++;
            await customer.WriteMarkerAsync(MarkerOf(revision, marked), cancellationToken);
        }

        if (create)
        {
            await customer.CreateAsync(wanted!.Value, revision.ToString(CultureInfo.InvariantCulture), cancellationToken);
        }

        foreach (var old in wanted is null ? ours : current.Where(t => t != keep))
        {
            await customer.DeleteAsync(old.Id, cancellationToken);
        }

        if (!markWanted && marked.Count > 0)
        {
            await customer.WriteMarkerAsync(MarkerOf(revision, []), cancellationToken); // nothing of ours is left
        }

        return before;
    }

    private static (int Revision, HashSet<string> Values) ParseMarker(string? marker)
    {
        var parts = (marker ?? string.Empty).Split(':', 2);
        return parts.Length == 2 && int.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out var revision)
            ? (revision, [.. parts[1].Split(',', StringSplitOptions.RemoveEmptyEntries)])
            : (0, []);
    }

    private static string MarkerOf(int revision, IEnumerable<string> values) =>
        revision.ToString(CultureInfo.InvariantCulture) + ":" + string.Join(',', values.Order(StringComparer.Ordinal));
}

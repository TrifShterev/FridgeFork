namespace FridgeFork.Domain.Catalogue;

public enum ProductStatus
{
    Active = 0,

    /// <summary>Created by the web engine or suggested by a user; an admin must approve it.</summary>
    PendingReview = 1,
}

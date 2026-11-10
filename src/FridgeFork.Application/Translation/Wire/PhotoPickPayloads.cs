namespace FridgeFork.Application.Translation.Wire;

// The JSON documents for AiTask.PickRecipePhoto. Empty strings stand in for "none" (never null), like the other tasks.

/// <summary>User turn for <see cref="Ai.AiTask.PickRecipePhoto"/>. An empty <c>Course</c> means none.</summary>
public sealed record RecipePhotoInputPayload(IReadOnlyList<RecipePhotoItemPayload> Recipes);

public sealed record RecipePhotoItemPayload(
    string RecipeRef,
    string Title,
    string Course,
    IReadOnlyList<PhotoCandidatePayload> Candidates);

public sealed record PhotoCandidatePayload(string Slug, string Title);

/// <summary>Answer for <see cref="Ai.AiTask.PickRecipePhoto"/>. An empty <c>Slug</c> means no candidate shows the dish.</summary>
public sealed record RecipePhotoOutputPayload(IReadOnlyList<RecipePhotoPickPayload> Picks);

public sealed record RecipePhotoPickPayload(string RecipeRef, string Slug);

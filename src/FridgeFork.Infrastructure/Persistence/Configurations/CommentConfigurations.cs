using FridgeFork.Domain.Comments;
using FridgeFork.Domain.Recipes;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace FridgeFork.Infrastructure.Persistence.Configurations;

internal sealed class CommentConfiguration : IEntityTypeConfiguration<Comment>
{
    public void Configure(EntityTypeBuilder<Comment> builder)
    {
        builder.ToTable("Comments");
        builder.HasKey(c => c.Id);

        builder.Property(c => c.Body).HasMaxLength(Comment.MaxBodyLength).IsRequired();
        builder.Property(c => c.RowVersion).IsRowVersion();

        // The recipe page reads one recipe's comments: top-level first, then each thread's replies, oldest first.
        builder.HasIndex(c => new { c.RecipeId, c.ThreadId, c.CreatedAt });

        // The admin moderation list reads the newest comments across recipes.
        builder.HasIndex(c => c.CreatedAt);

        // "My comments", the erasure of an account and the reply-notification lookup go by author.
        builder.HasIndex(c => new { c.AuthorId, c.CreatedAt });

        // CASCADE: removing a recipe for good removes its comments (the e2e reset hard-deletes recipes).
        // SET NULL: erasing an account keeps its comments, shown as "Deleted user". Both are accepted by SQL Server
        // because the two parents are unrelated tables: Recipes does not cascade from Users (Recipe.AuthorId is NO ACTION).
        builder.HasOne<Recipe>().WithMany().HasForeignKey(c => c.RecipeId).OnDelete(DeleteBehavior.Cascade);
        builder.HasOne<ApplicationUser>().WithMany().HasForeignKey(c => c.AuthorId).OnDelete(DeleteBehavior.SetNull);

        // NO ACTION: a self-reference cannot cascade on SQL Server (cycle). Comments are soft-deleted, so replies are
        // never orphaned; the only hard delete is the recipe's cascade, which removes the whole table slice at once.
        builder.HasOne<Comment>().WithMany().HasForeignKey(c => c.ThreadId).OnDelete(DeleteBehavior.NoAction);
        builder.HasOne<Comment>().WithMany().HasForeignKey(c => c.ReplyToId).OnDelete(DeleteBehavior.NoAction);
    }
}

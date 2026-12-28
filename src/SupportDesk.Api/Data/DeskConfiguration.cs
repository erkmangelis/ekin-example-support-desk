using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace SupportDesk.Api.Data;

internal sealed class HelpDeskConfiguration : IEntityTypeConfiguration<HelpDesk>
{
    public void Configure(EntityTypeBuilder<HelpDesk> builder)
    {
        builder.ToTable("HelpDesks");
        builder.HasKey(desk => desk.OrganizationId);
        builder.Property(desk => desk.OrganizationId).ValueGeneratedNever();
        builder.Property(desk => desk.Slug).HasMaxLength(HelpDesk.SlugMaxLength);
        builder.Property(desk => desk.Name).HasMaxLength(HelpDesk.NameMaxLength);
        builder.Property(desk => desk.Greeting).HasMaxLength(HelpDesk.GreetingMaxLength);
        // The public help page finds its desk by slug, before any organization is known.
        builder.HasIndex(desk => desk.Slug).IsUnique();
        builder.HasOne<Organization>().WithOne().HasForeignKey<HelpDesk>(desk => desk.OrganizationId).OnDelete(DeleteBehavior.Cascade);
    }
}

internal sealed class TicketConfiguration : IEntityTypeConfiguration<Ticket>
{
    public void Configure(EntityTypeBuilder<Ticket> builder)
    {
        builder.HasKey(ticket => ticket.Id);
        builder.Property(ticket => ticket.Id).ValueGeneratedNever();
        builder.Property(ticket => ticket.Version).IsRowVersion();
        builder.Property(ticket => ticket.Subject).HasMaxLength(Ticket.SubjectMaxLength);
        builder.Property(ticket => ticket.CustomerName).HasMaxLength(Ticket.CustomerNameMaxLength);
        builder.Property(ticket => ticket.CustomerEmail).HasMaxLength(Ticket.EmailMaxLength);
        builder.Property(ticket => ticket.Status).HasConversion<string>().HasMaxLength(20);
        builder.Property(ticket => ticket.Priority).HasConversion<string>().HasMaxLength(20);
        builder.Property(ticket => ticket.AssigneeId).HasMaxLength(450);
        builder.Property(ticket => ticket.AccessTokenHash).HasMaxLength(32);
        builder.Property(ticket => ticket.AccessTokenProtected).HasMaxLength(500);
        builder.HasIndex(ticket => new { ticket.OrganizationId, ticket.Number }).IsUnique();
        // The customer's link finds its ticket before any organization is known.
        builder.HasIndex(ticket => ticket.AccessTokenHash).IsUnique();
        builder.HasIndex(ticket => new { ticket.OrganizationId, ticket.Status, ticket.LastActivityAt });
        builder.HasIndex(ticket => new { ticket.OrganizationId, ticket.AssigneeId });
        builder.HasIndex(ticket => new { ticket.Status, ticket.SolvedAt });
        builder.HasMany(ticket => ticket.Messages).WithOne().HasForeignKey(message => message.TicketId).OnDelete(DeleteBehavior.Cascade);
    }
}

internal sealed class TicketMessageConfiguration : IEntityTypeConfiguration<TicketMessage>
{
    public void Configure(EntityTypeBuilder<TicketMessage> builder)
    {
        builder.HasKey(message => message.Id);
        builder.Property(message => message.Id).ValueGeneratedNever();
        builder.Property(message => message.Author).HasConversion<string>().HasMaxLength(20);
        builder.Property(message => message.AuthorUserId).HasMaxLength(450);
        builder.Property(message => message.AuthorName).HasMaxLength(TicketMessage.AuthorNameMaxLength);
        builder.Property(message => message.Body).HasMaxLength(TicketMessage.BodyMaxLength);
        builder.HasIndex(message => new { message.OrganizationId, message.TicketId, message.CreatedAt });
        builder.HasMany(message => message.Attachments).WithOne().HasForeignKey(attachment => attachment.MessageId).OnDelete(DeleteBehavior.Cascade);
    }
}

internal sealed class TicketAttachmentConfiguration : IEntityTypeConfiguration<TicketAttachment>
{
    public void Configure(EntityTypeBuilder<TicketAttachment> builder)
    {
        builder.HasKey(attachment => new { attachment.MessageId, attachment.FileId });
        builder.HasIndex(attachment => new { attachment.OrganizationId, attachment.FileId }).IsUnique();
        // Cascade, not Restrict: Ekin's DataDeletion erases tenant tables in name order, Files before TicketAttachments.
        builder.HasOne(attachment => attachment.File).WithMany().HasForeignKey(attachment => attachment.FileId).OnDelete(DeleteBehavior.Cascade);
    }
}

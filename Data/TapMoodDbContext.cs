using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;
using TapMood.Api.Models;

namespace TapMood.Api.Data;

public sealed class TapMoodDbContext(DbContextOptions<TapMoodDbContext> options) : DbContext(options)
{
    public static readonly Guid CurrentUserId = Guid.Parse("10000000-0000-0000-0000-000000000001");
    public static readonly Guid DefaultGroupId = Guid.Parse("20000000-0000-0000-0000-000000000001");
    public static readonly Guid DefaultSettingsId = Guid.Parse("90000000-0000-0000-0000-000000000001");

    public DbSet<User> Users => Set<User>();
    public DbSet<Group> Groups => Set<Group>();
    public DbSet<GroupMember> GroupMembers => Set<GroupMember>();
    public DbSet<CheckIn> CheckIns => Set<CheckIn>();
    public DbSet<CheckInReaction> CheckInReactions => Set<CheckInReaction>();
    public DbSet<CheckInComment> CheckInComments => Set<CheckInComment>();
    public DbSet<Notification> Notifications => Set<Notification>();
    public DbSet<ChatMessage> ChatMessages => Set<ChatMessage>();
    public DbSet<ChatMessageRead> ChatMessageReads => Set<ChatMessageRead>();
    public DbSet<ChatMedia> ChatMedia => Set<ChatMedia>();
    public DbSet<ChatReaction> ChatReactions => Set<ChatReaction>();
    public DbSet<ChatMessagePin> ChatMessagePins => Set<ChatMessagePin>();
    public DbSet<ChatMessageHidden> ChatMessageHidden => Set<ChatMessageHidden>();
    public DbSet<AppSettings> AppSettings => Set<AppSettings>();
    public DbSet<GroupRole> GroupRoles => Set<GroupRole>();
    public DbSet<RolePermission> RolePermissions => Set<RolePermission>();
    public DbSet<GroupEmoji> GroupEmojis => Set<GroupEmoji>();
    public DbSet<GroupInvite> GroupInvites => Set<GroupInvite>();
    public DbSet<MoodSyncMessage> MoodSyncMessages => Set<MoodSyncMessage>();
    public DbSet<ChatTheme> ChatThemes => Set<ChatTheme>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        var moodConverter = new EnumToStringConverter<MoodType>();

        modelBuilder.Entity<User>(entity =>
        {
            entity.HasKey(user => user.Id);
            entity.HasIndex(user => user.Email).IsUnique();
            entity.Property(user => user.DisplayName).HasMaxLength(80).IsRequired();
            entity.Property(user => user.Email).HasMaxLength(120).IsRequired();
            entity.Property(user => user.Initial).HasMaxLength(4).IsRequired();
            entity.Property(user => user.AvatarUrl).HasMaxLength(400);
            entity.Property(user => user.PasswordHash).HasMaxLength(400).IsRequired();
            entity.Property(user => user.AuthProvider).HasMaxLength(40).IsRequired();
            entity.Property(user => user.ShareLocationOnVlogMap).HasDefaultValue(true);
            entity.Property(user => user.Username).HasMaxLength(20);
            entity.HasIndex(user => user.Username).IsUnique();
            entity.Property(user => user.Pronouns).HasMaxLength(24);
            entity.Property(user => user.PhoneNumber).HasMaxLength(20);
            entity.HasIndex(user => user.PhoneNumber).IsUnique();
            entity.Property(user => user.Bio).HasMaxLength(100);
            entity.Property(user => user.TimeZone).HasMaxLength(80);
            entity.Property(user => user.Language).HasMaxLength(12);
            entity.Property(user => user.City).HasMaxLength(100);
            entity.Property(user => user.CountryCode).HasMaxLength(2);
            entity.Property(user => user.AvatarPreset).HasMaxLength(80);
        });

        modelBuilder.Entity<Group>(entity =>
        {
            entity.HasKey(group => group.Id);
            entity.Property(group => group.Name).HasMaxLength(80).IsRequired();
            entity.Property(group => group.Description).HasMaxLength(240);
        });

        modelBuilder.Entity<GroupMember>(entity =>
        {
            entity.HasKey(member => member.Id);
            entity.Property(member => member.StatusText).HasMaxLength(80).IsRequired();
            entity.Property(member => member.Nickname).HasMaxLength(80);
            entity.Property(member => member.Tags).HasMaxLength(240);
            entity.Property(member => member.Mood).HasConversion(moodConverter).HasMaxLength(24);
            entity.HasOne(member => member.User).WithMany().HasForeignKey(member => member.UserId);
            entity.HasOne(member => member.Group).WithMany().HasForeignKey(member => member.GroupId);
            entity.HasOne(member => member.Role).WithMany().HasForeignKey(member => member.RoleId);
            entity.HasIndex(member => new { member.GroupId, member.UserId }).IsUnique();
        });

        modelBuilder.Entity<GroupRole>(entity =>
        {
            entity.HasKey(role => role.Id);
            entity.Property(role => role.Name).HasMaxLength(80).IsRequired();
            entity.Property(role => role.Color).HasMaxLength(16).IsRequired();
            entity.HasOne(role => role.Group).WithMany().HasForeignKey(role => role.GroupId);
            entity.HasIndex(role => new { role.GroupId, role.Name }).IsUnique();
        });

        modelBuilder.Entity<RolePermission>(entity =>
        {
            entity.HasKey(permission => permission.Id);
            entity.Property(permission => permission.Resource).HasMaxLength(80).IsRequired();
            entity.Property(permission => permission.Action).HasMaxLength(40).IsRequired();
            entity.HasOne(permission => permission.Role).WithMany().HasForeignKey(permission => permission.RoleId);
            entity.HasIndex(permission => new { permission.RoleId, permission.Resource, permission.Action }).IsUnique();
        });

        modelBuilder.Entity<GroupEmoji>(entity =>
        {
            entity.HasKey(emoji => emoji.Id);
            entity.Property(emoji => emoji.Name).HasMaxLength(80).IsRequired();
            entity.Property(emoji => emoji.Value).HasMaxLength(400).IsRequired();
            entity.Property(emoji => emoji.Type).HasMaxLength(24).IsRequired();
            entity.HasIndex(emoji => new { emoji.GroupId, emoji.Name }).IsUnique();
        });

        modelBuilder.Entity<GroupInvite>(entity =>
        {
            entity.HasKey(invite => invite.Id);
            entity.Property(invite => invite.Token).HasMaxLength(80).IsRequired();
            entity.Property(invite => invite.EmailOrPhone).HasMaxLength(120).IsRequired();
            entity.HasOne(invite => invite.Group).WithMany().HasForeignKey(invite => invite.GroupId);
            entity.HasIndex(invite => invite.Token).IsUnique();
            entity.HasIndex(invite => new { invite.GroupId, invite.EmailOrPhone });
        });

        modelBuilder.Entity<CheckIn>(entity =>
        {
            entity.HasKey(checkIn => checkIn.Id);
            entity.Property(checkIn => checkIn.Mood).HasConversion(moodConverter).HasMaxLength(24);
            entity.Property(checkIn => checkIn.PlaceName).HasMaxLength(120);
            entity.Property(checkIn => checkIn.VideoUrl).HasMaxLength(400).IsRequired();
            entity.Property(checkIn => checkIn.Note).HasMaxLength(280);
            entity.HasOne(checkIn => checkIn.User).WithMany().HasForeignKey(checkIn => checkIn.UserId);
            entity.HasOne(checkIn => checkIn.Group).WithMany().HasForeignKey(checkIn => checkIn.GroupId);
        });
        modelBuilder.Entity<CheckInReaction>(entity =>
        {
            entity.HasKey(item => item.Id);
            entity.Property(item => item.Emoji).HasMaxLength(8).IsRequired();
            entity.HasIndex(item => new { item.CheckInId, item.UserId }).IsUnique();
        });
        modelBuilder.Entity<CheckInComment>(entity =>
        {
            entity.HasKey(item => item.Id);
            entity.Property(item => item.Content).HasMaxLength(500).IsRequired();
            entity.HasOne(item => item.User).WithMany().HasForeignKey(item => item.UserId);
            entity.HasIndex(item => new { item.CheckInId, item.CreatedAt });
        });

        modelBuilder.Entity<Notification>(entity =>
        {
            entity.HasKey(notification => notification.Id);
            entity.Property(notification => notification.Title).HasMaxLength(120).IsRequired();
            entity.Property(notification => notification.Body).HasMaxLength(400).IsRequired();
            entity.HasOne<User>().WithMany().HasForeignKey(notification => notification.UserId);
        });

        modelBuilder.Entity<ChatMessage>(entity =>
        {
            entity.HasKey(message => message.Id);
            entity.Property(message => message.Message).HasMaxLength(1000).IsRequired();
            entity.HasOne(message => message.User).WithMany().HasForeignKey(message => message.UserId);
            entity.HasOne(message => message.RecipientUser).WithMany().HasForeignKey(message => message.RecipientUserId);
            entity.HasOne<Group>().WithMany().HasForeignKey(message => message.GroupId);
            entity.HasIndex(message => new { message.GroupId, message.UserId, message.RecipientUserId });
        });

        modelBuilder.Entity<ChatMedia>(entity =>
        {
            entity.HasKey(item => item.Id);
            entity.Property(item => item.Url).HasMaxLength(500).IsRequired();
            entity.Property(item => item.PublicId).HasMaxLength(300).IsRequired();
            entity.Property(item => item.MediaType).HasMaxLength(12).IsRequired();
            entity.Property(item => item.FileName).HasMaxLength(240).IsRequired();
            entity.HasOne(item => item.Message).WithMany().HasForeignKey(item => item.MessageId).OnDelete(DeleteBehavior.Cascade);
        });
        modelBuilder.Entity<ChatReaction>(entity =>
        {
            entity.HasKey(item => item.Id);
            entity.Property(item => item.Emoji).HasMaxLength(8).IsRequired();
            entity.HasIndex(item => new { item.MessageId, item.UserId }).IsUnique();
        });
        modelBuilder.Entity<ChatMessagePin>(entity =>
        {
            entity.HasKey(item => item.Id);
            entity.HasIndex(item => new { item.MessageId, item.UserId }).IsUnique();
        });
        modelBuilder.Entity<ChatMessageHidden>(entity =>
        {
            entity.HasKey(item => item.Id);
            entity.HasIndex(item => new { item.MessageId, item.UserId }).IsUnique();
        });

        modelBuilder.Entity<ChatMessageRead>(entity =>
        {
            entity.HasKey(read => read.Id);
            entity.HasOne(read => read.Message).WithMany().HasForeignKey(read => read.MessageId);
            entity.HasOne(read => read.User).WithMany().HasForeignKey(read => read.UserId);
            entity.HasIndex(read => new { read.MessageId, read.UserId }).IsUnique();
            entity.HasIndex(read => new { read.UserId, read.ReadAt });
        });

        modelBuilder.Entity<AppSettings>(entity =>
        {
            entity.HasKey(settings => settings.Id);
            entity.Property(settings => settings.DailyVlogMergeTime).HasMaxLength(5).IsRequired();
            entity.HasOne(settings => settings.Group).WithMany().HasForeignKey(settings => settings.GroupId);
            entity.HasIndex(settings => settings.GroupId).IsUnique();
        });
        modelBuilder.Entity<MoodSyncMessage>(entity =>
        {
            entity.HasKey(message => message.Id);
            entity.Property(message => message.Content).HasMaxLength(4000).IsRequired();
            entity.HasIndex(message => new { message.GroupId, message.UserId, message.CreatedAt });
        });
        modelBuilder.Entity<ChatTheme>(entity =>
        {
            entity.HasKey(theme => theme.Id);
            entity.Property(theme => theme.ThemeKey).HasMaxLength(24).IsRequired();
            entity.HasIndex(theme => new { theme.GroupId, theme.UserAId, theme.UserBId }).IsUnique();
        });
    }
}

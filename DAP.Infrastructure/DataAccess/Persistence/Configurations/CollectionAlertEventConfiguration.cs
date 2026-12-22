using DAP.Core.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace DAP.Infrastructure.DataAccess.Persistence.Configurations;

/// <summary>保存告警历史并限制每个对象和规则只有一个未关闭事件。</summary>
public sealed class CollectionAlertEventConfiguration : IEntityTypeConfiguration<CollectionAlertEvent>
{
    public void Configure(EntityTypeBuilder<CollectionAlertEvent> builder)
    {
        builder.ToTable("collection_alert_events");
        builder.HasKey(item => item.Id);
        builder.Property(item => item.Id).HasColumnName("id");
        builder.Property(item => item.SubjectId).HasColumnName("subject_id").IsRequired();
        builder.Property(item => item.Kind).HasColumnName("kind").HasMaxLength(40).IsRequired();
        builder.Property(item => item.SubjectCode).HasColumnName("subject_code").HasMaxLength(100).IsRequired();
        builder.Property(item => item.Title).HasColumnName("title").HasMaxLength(100).IsRequired();
        builder.Property(item => item.RaisedAt).HasColumnName("raised_at").IsRequired();
        builder.Property(item => item.AcknowledgedAt).HasColumnName("acknowledged_at");
        builder.Property(item => item.AcknowledgedBy).HasColumnName("acknowledged_by").HasMaxLength(100);
        builder.Property(item => item.ClosedAt).HasColumnName("closed_at");
        builder.Property(item => item.CloseReason).HasColumnName("close_reason").HasMaxLength(40);
        builder.Property(item => item.LastAttemptAt).HasColumnName("last_attempt_at");
        builder.Property(item => item.RaisedNotifiedAt).HasColumnName("raised_notified_at");
        builder.Property(item => item.RecoveryNotifiedAt).HasColumnName("recovery_notified_at");
        builder.HasIndex(item => new { item.SubjectId, item.Kind }).IsUnique()
            .HasFilter("closed_at IS NULL").HasDatabaseName("ux_collection_alert_events_active");
        builder.HasIndex(item => item.RaisedAt).IsDescending().HasDatabaseName("ix_collection_alert_events_raised_at");
    }
}

namespace Nunam.Core.Entities
{
    /// <summary>A conversation on the Ask page, kept only for users who chose to keep them.</summary>
    public class AssistantConversation : EntityBase
    {
        public Guid UserId { get; set; }
        public User User { get; set; } = default!;

        /// <summary>The first question, shortened.</summary>
        public string Title { get; set; } = default!;

        /// <summary>When the last message was added, for listing newest first.</summary>
        public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.UtcNow;

        public ICollection<AssistantMessage> Messages { get; set; } = [];
    }

    public enum AssistantRole
    {
        User,
        Assistant,
    }

    public class AssistantMessage : EntityBase
    {
        public Guid ConversationId { get; set; }
        public AssistantConversation Conversation { get; set; } = default!;

        public AssistantRole Role { get; set; }
        public string Text { get; set; } = default!;

        /// <summary>The searches the assistant ran for this answer, as typed in the search box.</summary>
        public string[] Searches { get; set; } = [];

        /// <summary>The files it showed, with why, as JSON: <c>[{"id": …, "reason": …}]</c>. Files are looked up again when shown, so access still applies.</summary>
        public string? Files { get; set; }
    }
}

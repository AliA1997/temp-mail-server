namespace TempMail.Domain;

/// <summary>
/// Domain service: decides which conversation thread a new message belongs to.
/// A reply joins the thread of the first known message it references (In-Reply-To, then
/// References newest-first); otherwise it starts a new thread keyed by its own Message-ID.
/// </summary>
public static class ThreadingPolicy
{
    public static string ResolveThreadId(
        string messageId, string? inReplyTo, IReadOnlyList<string> references,
        Func<string, string?> findThreadOfMessageId)
    {
        var candidates = new List<string>();
        if (!string.IsNullOrWhiteSpace(inReplyTo)) candidates.Add(inReplyTo);
        candidates.AddRange(references.Reverse());
        foreach (var id in candidates)
        {
            var thread = findThreadOfMessageId(Normalize(id));
            if (thread is not null) return thread;
        }
        // Unknown parent: thread on the oldest reference so later siblings still group together.
        return Normalize(references.Count > 0 ? references[0] : inReplyTo ?? messageId);
    }

    public static string Normalize(string messageId) => messageId.Trim().Trim('<', '>').ToLowerInvariant();
}

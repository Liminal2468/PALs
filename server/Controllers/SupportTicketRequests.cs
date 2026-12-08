using System.ComponentModel.DataAnnotations;

namespace Palsys.Server.Controllers;

/// <summary>Payload for creating a support ticket.</summary>
public sealed record CreateSupportTicketRequest
{
    /// <summary>Optional support category.</summary>
    [MaxLength(80)]
    public string? Category { get; init; }

    /// <summary>Optional subject shown in the ticket inbox.</summary>
    [MaxLength(180)]
    public string? Subject { get; init; }

    /// <summary>The learner's opening report.</summary>
    [Required, MaxLength(4000)]
    public required string Message { get; init; }

    /// <summary>Selected support staff account; null assigns a random eligible staff member.</summary>
    public long? AssignedStaffUserId { get; init; }
}

/// <summary>Payload for adding a message to a support ticket.</summary>
public sealed record CreateSupportTicketMessageRequest
{
    /// <summary>Message text to add to the conversation.</summary>
    [Required, MaxLength(4000)]
    public required string Message { get; init; }
}

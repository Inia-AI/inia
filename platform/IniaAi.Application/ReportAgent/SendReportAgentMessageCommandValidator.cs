using FluentValidation;

namespace IniaAi.Application.ReportAgent;

public sealed class SendReportAgentMessageCommandValidator : AbstractValidator<SendReportAgentMessageCommand>
{
    public const int MESSAGE_MAX_LENGTH = 8000;
    public const int QUOTE_MAX_LENGTH = 2000;

    public SendReportAgentMessageCommandValidator()
    {
        _ = RuleFor(command => command.OrganizationId).NotEmpty();
        _ = RuleFor(command => command.UserId).NotEmpty();
        _ = RuleFor(command => command.ExecutionId).NotEmpty();
        _ = RuleFor(command => command.ConversationId).NotEmpty();
        _ = RuleFor(command => command.Request.Message)
            .Must(static message => !string.IsNullOrWhiteSpace(message))
            .WithMessage("The message is empty. Write your question to Inia, then send it.")
            .MaximumLength(MESSAGE_MAX_LENGTH)
            .WithMessage($"The message is longer than {MESSAGE_MAX_LENGTH} characters. Shorten it, then send it again.");

        When(static command => command.Request.Place is not null, () =>
        {
            _ = RuleFor(command => command.Request.Place!)
                .Must(static place => (place.ParagraphId is null) != (place.DocumentId is null))
                .WithMessage("The place your message points at names both a paragraph and a document, or neither. Name one of them.");
            _ = RuleFor(command => command.Request.Place!.Page)
                .NotNull()
                .GreaterThanOrEqualTo(1)
                .When(static command => command.Request.Place!.DocumentId is not null)
                .WithMessage("The place your message points at names a document but no page. Give the page, counting from one.");
            _ = RuleFor(command => command.Request.Place!.Quote)
                .Must(static quote => !string.IsNullOrWhiteSpace(quote))
                .WithMessage("The place your message points at has no selected text. Select the words or figure, then send the message.")
                .MaximumLength(QUOTE_MAX_LENGTH)
                .WithMessage($"The selected text is longer than {QUOTE_MAX_LENGTH} characters. Select less, then send the message.");
        });
    }
}

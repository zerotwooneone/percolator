// SPECIFICATION GOVERNANCE: Read Percolator.Desktop/spec/ViewModel.spec.md before modifying this file.

namespace Percolator.Desktop.Features.Chats.Models;

/// <summary>Filter applied to the unified chats sidebar list.</summary>
public enum ConversationListFilter
{
    All = 0,
    Direct = 1,
    Groups = 2
}

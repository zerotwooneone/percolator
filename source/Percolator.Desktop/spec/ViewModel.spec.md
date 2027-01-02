<!-- SPECIFICATION GOVERNANCE: Governed by Percolator.Desktop/spec/spec.spec.md -->

# Avalonia ViewModel Specification (`ViewModel.spec.md`)

This specification governs all ViewModel classes, presentation logic, and unit tests across `Percolator.Desktop`. All unit testing must adhere to the core principles in [`source/unit-testing.md`](../../unit-testing.md).

Any file governed by this specification MUST include this header comment on line 1:
```csharp
// SPECIFICATION GOVERNANCE: Read Percolator.Desktop/spec/ViewModel.spec.md before modifying this file.
```

---

## 1. Quick Rules & Invariants

| ID | Category | MUST DO (Mandatory) | MUST NOT DO (Strictly Prohibited) |
| :-: | :--- | :--- | :--- |
| **[VM-001]** | **Base Class Lifecycle** | Inherit from `ViewModelBase` (`ObservableObject` + `DisposableBag Bag` + `IDisposable`). Override `DisposeCore()` for custom teardown and MUST call `base.DisposeCore()`. | MUST NOT inherit from raw `ObservableObject` without disposable lifecycle management, or override `DisposeCore()` without calling `base.DisposeCore()` (leaks `DisposableBag`). |
| **[VM-002]** | **Absolute UI Isolation** | Keep ViewModels 100% UI-agnostic. ViewModels communicate via primitives, flat records, and commands. | MUST NOT import `Avalonia.Controls`, `Avalonia.Visual`, or reference `Window` / `Control` instances or raw pixel dimensions in ViewModels. |
| **[VM-003]** | **Mandatory Constructor DI** | Declare all required dependencies as non-nullable constructor parameters (`dep ?? throw new ArgumentNullException()`). | MUST NOT declare nullable required parameters (`dep = null`) or default mock fallbacks to take shortcuts in tests. |
| **[VM-004]** | **Service Locator Prohibition** | Inject domain, application, or presentation dependencies explicitly. | MUST NOT inject `IServiceProvider`, `App.Services`, or call `sp.GetRequiredService<T>()` inside a ViewModel. |
| **[VM-005]** | **CommunityToolkit Generators** | Use `[ObservableProperty]` for state fields and `[RelayCommand]` for actions. Use `[NotifyCanExecuteChangedFor(nameof(...))]` to signal command state transitions. | MUST NOT write hand-rolled `INotifyPropertyChanged` boilerplate or manual `ICommand` implementations. MUST NOT call `OnPropertyChanged()` manually inside generated property setters. |
| **[VM-006]** | **CQRS Read Projections** | Populate UI collections and lists via dedicated query services returning flat, immutable DTO snapshots. | MUST NOT query write-side domain aggregate repositories or mutate domain aggregate entities directly within ViewModels. |
| **[VM-007]** | **Time Virtualization** | Inject `TimeProvider` or `IDateTimeProvider` for all timestamps, delays, or interval clocks. | MUST NOT invoke `DateTime.UtcNow`, `DateTime.Now`, or unvirtualized `Task.Delay(N)` in ViewModels. |
| **[VM-008]** | **Reactive Stream Anchoring** | Author reactive pipelines according to [`R3.spec.md`](./R3.spec.md) and anchor all subscriptions via `.AddTo(ref Bag)` ([R3-005]). | MUST NOT create unanchored observable subscriptions or pass `Bag` by value. |
| **[VM-009]** | **Child ViewModel Factories** | Instantiate dynamic child ViewModels that carry DI dependencies via injected factory delegates (`Func<TChildViewModel>`). Pure zero-DI row/item presentation wrappers (e.g. `ChatMessageViewModel`, `FileTransferItemViewModel`) MAY be constructed via `new`. | MUST NOT pass ambient `IServiceProvider` to child ViewModels or instantiate children via `new` with transitive parent DI dependencies. |
| **[VM-010]** | **State-Based Testing** | Unit tests MUST assert observable public state, collection contents, and domain outcomes. | MUST NOT assert internal mock call counts (`Received(1)`, `Verify()`) or method call sequences. |
| **[VM-011]** | **Zero-Value Test Elimination** | Delete or refuse to write brittle mock verification tests, compiler property tests, `Task.Delay` tests, and container count assertions. | MUST NOT commit tests that verify framework mechanics instead of system requirements. |
| **[VM-012]** | **Test Runner Separation** | Execute 90%+ of ViewModel tests as standard in-memory tests (`[Test]` in NUnit / `[Fact]` in xUnit). Reserve headless tests (`[AvaloniaTest]` / `[AvaloniaFact]`) strictly for UI/dispatcher integration. | MUST NOT run headless UI tests for pure in-memory state transition and command logic. |
| **[VM-013]** | **Mandatory Logic Testing vs. Pure State** | Any ViewModel containing significant business logic (state machine transitions, asynchronous commands, custom validation, or reactive pipelines) MUST have an associated unit test suite in `Percolator.Desktop.Tests` complying with [`unit-testing.md`](../../unit-testing.md). | MUST NOT write ritualistic unit tests for simple presentation models or DTOs containing only auto-properties and zero logic (violates token economy and provides zero regression value). |
| **[VM-014]** | **Transfer Dismissal Persistence** | `ChatViewModel` persists transfer dismissals through the session-scoped `ITransferDismissalService` (instance state over `IDesktopSettingsRepository`, key `chat.dismissedTransferSessions`); `RefreshTransfersAsync` is a thin orchestrator (fetch → `GetDismissedAsync` → `ReconcileTransfers` → `UpdateTransfersSummary` → `PruneAsync` on the *unfiltered* session set). `UpdateTransfersSummary` is the single funnel for `HasActiveTransfers`/`TransfersSummaryText`/`HasDismissibleTransfers`. | MUST NOT keep dismissed-id caches in `static` state (persona-switch bleed), prune against the filtered `_transfersList` (deletes every stored id), or dismiss without recomputing summary state (stale empty header). |
| **[VM-014]** | **Dialog & Confirmation Ingress** | Route all user confirmations, modal dialogs, and platform pickers through the application's injected dialog service abstraction, awaited as a `Task<TResult>`. | MUST NOT instantiate windows or dialog controls directly, invoke platform display APIs, reference visual roots, or expose view-assigned callback delegates for dialog display in ViewModels. |
| **[VM-015]** | **Computed Properties vs. Converters** | Expose UI state transformations (e.g. `HasErrors`, `FormattedCount`, `IsActionVisible`) as computed ViewModel properties or R3 projections. | MUST NOT create single-use `IValueConverter` classes for simple boolean or formatting transformations that can be tested in pure C#. |
| **[VM-016]** | **Form Validation (`INotifyDataErrorInfo`)** | Implement input form validation by inheriting from CommunityToolkit’s `ObservableValidator` and applying standard validation attributes (`[Required]`, `[MinLength]`). | MUST NOT hand-roll ad-hoc boolean error flags when Avalonia natively renders validation rings and tooltips for `INotifyDataErrorInfo`. |
| **[VM-017]** | **UI State Service Consumption** | Consume shared presentation state via injected UI State Services ([`UiStateService.spec.md`](./UiStateService.spec.md)). ViewModels MUST marshal service notifications onto the UI thread (`.ObserveOnCurrentSynchronizationContext()`) before assigning to UI-bound properties, and MUST mutate state via semantic service methods. | MUST NOT reference other ViewModels directly to share state, mutate service collections or `[ObservableProperty]` fields on shared state-service models directly ([UISS-011]), or omit UI thread marshaling when consuming free-threaded state service streams. |
| **[VM-018]** | **Compiled Bindings & Source Generator Contracts** | Adhere strictly to CommunityToolkit source generator conventions (`_field` -> `Property`, `MethodAsync` -> `MethodCommand`). Specify explicit `x:DataType` scopes on Views and `DataTemplate` boundaries. | MUST NOT omit `x:DataType` in Views or templates, rely on reflection-based binding resolution, or declare manual wrapper properties/commands that collide with source-generated members. |
| **[VM-019]** | **Collection View Synchronization & Event Dispatching** | Synchronize collections via `ISynchronizedView.ToNotifyCollectionChanged(...)`, conditionally passing `SynchronizationContextCollectionEventDispatcher.Current` only when `SynchronizationContext.Current != null`. Dispose views and collections via `Bag.Add(...)` and dispose projected item ViewModels via `view.ObserveRemove()`. | MUST NOT access `SynchronizationContextCollectionEventDispatcher.Current` unconditionally without checking `SynchronizationContext.Current != null` (throws `TypeInitializationException` in test runners), or fail to anchor `ISynchronizedView` and collection to `Bag`. |
| **[VM-020]** | **Root vs. Scoped DI Lifetime Boundary** | Root-resolved ViewModels (Shell, Sidebars, Inspector, Modal Dialogs) MUST consume shared state via UI State Services (`[VM-017]`) or route scoped queries/mutations through a dedicated stateless action service (`IInspectorActionService`, `IPeerProfileActionService`). | MUST NOT inject Scoped services (e.g. `IPeerProfileQueryService`, `DbContext`) or `IServiceScopeFactory` directly into root-resolved ViewModels (breaks `ValidateScopes` and `DesktopArchitectureBoundaryTests`). |

---

## 2. High-Value, Low-Brittle Testing Discipline

All unit testing across `Percolator.Desktop.Tests` is authoritatively governed by the repository standards in [`source/unit-testing.md`](../../unit-testing.md) (*DIRECTIVE: SYSTEM STANDARDS FOR ROBUST UNIT TESTING*).

### 2.1 Testing Significance Threshold ([VM-013])

To maximize token economy and avoid brittle test sprawl, we strictly distinguish between **significant logic** and **pure state**:

| Category | Significance Criteria | Unit Testing Requirement |
| :--- | :--- | :--- |
| **Significant Logic ViewModel** | Coordinates async commands (`[RelayCommand]`), drives state machine transitions, performs input validation, or manages reactive stream pipelines. | **MANDATORY**: Must have comprehensive, state-based unit tests in `Percolator.Desktop.Tests` (e.g. `MainWindowViewModelTests`, `IdentityGateViewModelTests`). |
| **Pure State / DTO ViewModel** | Flat presentation records, item summaries, or value wrappers containing auto-properties with zero commands, zero reactive pipelines, and zero business logic. | **STRICTLY PROHIBITED**: Do not write tests that merely verify `vm.Property = x; Assert.Equal(x, vm.Property);`. This tests compiler auto-properties, wasting tokens with zero defect protection. |

### 2.2 State-Based vs. Interaction-Based Testing ([VM-010])
ViewModel unit tests MUST verify **observable state and domain outcomes**, never internal method calls or mock invocation sequences:

| Brittle Interaction-Based Testing (STRICTLY PROHIBITED) | High-Value State-Based Testing (MANDATORY) |
| :--- | :--- |
| Asserting internal call counts: `mockRepo.Received(1).Save(...)` | Asserting public state: `vm.Status.Should().Be(Completed)` |
| Mocking deep interface chains: `when(m.A().B().C()).then(...)` | Using lightweight **in-memory Fakes** (`FakeContactQueryService`) |
| Breaks on every internal refactor even when UI works perfectly | Resilient: logic can refactor completely while tests verify real outcomes |

### 2.3 Tests to DELETE Immediately (or Never Write) ([VM-011])
1. **DELETE: Mock Call Verification Tests (`Received(N)`, `Verify(Times.Once)`)**:
   * *Bad*: `mockService.Received(1).NotifyUser(Arg.Any<string>());`
   * *Why*: Tests internal implementation wiring rather than user outcomes. Assert that `vm.Notifications` contains the expected item instead.
2. **DELETE: Boilerplate Property Tests**:
   * *Bad*: `vm.SearchText = "abc"; Assert.Equal("abc", vm.SearchText);`
   * *Why*: Tests the C# compiler and `[ObservableProperty]` generator. Provides zero regression protection.
3. **DELETE: Real-Time Delay Tests (`Task.Delay(N)`)**:
   * *Bad*: `await Task.Delay(200); Assert.True(vm.IsLoaded);`
   * *Why*: Flaky under CI load and machine variance. Use `FakeTimeProvider.Advance(TimeSpan)` or deterministic signal awaiting.
4. **DELETE: Magic Container Count Assertions**:
   * *Bad*: `services.Should().HaveCount(14);`
   * *Why*: Breaks whenever any unrelated service is registered. Assert specific capability containment (`services.Should().Contain(...)`).

### 2.4 Test Runner Separation ([VM-012])
* **Standard Unit Tests (`[Test]` / `[Fact]`)**:
  * Tests commands, property updates, validation, and state transitions in memory. Fast, deterministic, zero UI platform overhead.
* **Headless UI Tests (`[AvaloniaTest]` / `[AvaloniaFact]`)**:
  * Reserve headless test runners (via `Avalonia.Headless.NUnit` / `XUnit`) strictly for tests verifying **XAML data bindings, control templates, or `Dispatcher.UIThread` marshaling**.

---

## 3. Micro-Diff Examples: Bad vs. Good

### 3.1 Dependency Injection & Service Locator ([VM-003], [VM-004])
```csharp
// ❌ BAD: Service locator + nullable required dependency
public sealed class ChatViewModel : ViewModelBase
{
    public ChatViewModel(IServiceProvider sp, IChatService? chatService = null)
    {
        var repo = sp.GetRequiredService<IChatRepository>(); // VIOLATION: Service locator!
    }
}

// ✅ GOOD: Pure constructor injection with non-nullable parameters
public sealed class ChatViewModel : ViewModelBase
{
    private readonly IChatService _chatService;
    private readonly IChatMessageQueryService _queryService;

    public ChatViewModel(IChatService chatService, IChatMessageQueryService queryService)
    {
        _chatService = chatService ?? throw new ArgumentNullException(nameof(chatService));
        _queryService = queryService ?? throw new ArgumentNullException(nameof(queryService));
    }
}
```

### 3.2 CommunityToolkit Source Generation ([VM-005])
```csharp
// ❌ BAD: Hand-rolled boilerplate with manual event triggers
public class PersonaViewModel : ViewModelBase
{
    private string _displayName = string.Empty;
    public string DisplayName
    {
        get => _displayName;
        set
        {
            if (_displayName != value)
            {
                _displayName = value;
                OnPropertyChanged(); // VIOLATION: Redundant hand-rolled boilerplate
            }
        }
    }
}

// ✅ GOOD: Source-generated observable properties and partial notifications
public partial class PersonaViewModel : ViewModelBase
{
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(SavePersonaCommand))]
    private string _displayName = string.Empty;

    [RelayCommand(CanExecute = nameof(CanSave))]
    private async Task SavePersonaAsync()
    {
        // Execution
    }

    private bool CanSave() => !string.IsNullOrWhiteSpace(DisplayName);
}
```

### 3.3 State-Based vs. Brittle Interaction Testing ([VM-010], [VM-011])
```csharp
// ❌ BAD (Brittle): Asserts internal mock invocations; breaks on any internal refactor
[Test]
public async Task SubmitOrder_Calls_Repository_Once()
{
    var mockRepo = new Mock<IOrderRepository>();
    var vm = new OrderViewModel(mockRepo.Object);

    await vm.SubmitCommand.ExecuteAsync(null);

    // BRITTLE: Breaks if method is renamed, batched, or deferred
    mockRepo.Verify(r => r.SaveOrderAsync(It.IsAny<Order>()), Times.Once);
}

// ✅ GOOD (High-Value): Asserts user-facing observable state using an in-memory fake
[Test]
public async Task SubmitOrder_Transitions_State_To_Completed()
{
    var fakeRepo = new FakeOrderRepository();
    var vm = new OrderViewModel(fakeRepo);

    await vm.SubmitCommand.ExecuteAsync(null);

    // RESILIENT: Tests observable domain state and outcomes
    vm.Status.Should().Be(OrderStatus.Completed);
    vm.ErrorMessage.Should().BeNull();
    fakeRepo.SavedOrders.Should().ContainSingle();
}
```

### 3.4 Modal / Dialog Ingress via Injected Abstractions ([VM-014])
```csharp
// ❌ BAD: ViewModel instantiates and launches an OS window directly
[RelayCommand]
private async Task DeletePersonaAsync()
{
    var dialog = new ConfirmDeleteWindow();
    if (await dialog.ShowDialog<bool>(_mainWindow)) // VIOLATION: UI coupling in ViewModel!
    {
        await _repository.DeleteAsync();
    }
}

// ✅ GOOD: Asynchronous dialog service abstraction injected via constructor
[RelayCommand]
private async Task DeletePersonaAsync()
{
    var confirmed = await _dialogService.ConfirmAsync(
        "Delete Persona", 
        "Are you sure you want to delete this cryptographic identity?");

    if (confirmed)
    {
        await _personaService.DeleteAsync(SelectedPersona.Id);
    }
}
```

### 3.5 Computed Properties vs. Value Converters ([VM-015])
```csharp
// ❌ BAD: Creating a separate, untestable IValueConverter for simple boolean logic
public class HasMessagesToBoolConverter : IValueConverter { ... }

// ✅ GOOD: Testable computed property directly on the ViewModel
public partial class ConversationViewModel : ViewModelBase
{
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasMessages))]
    private int _messageCount;

    public bool HasMessages => MessageCount > 0;
}
```

### 3.6 Compiled Bindings & Source Generator Contracts ([VM-018])
```csharp
// ❌ BAD: Hand-rolled commands/properties and missing DataType causing reflection fallback
<!-- In XAML: <UserControl> (missing x:DataType="vm:PendingRequestsPanelViewModel") -->
public partial class PendingRequestsPanelViewModel : ViewModelBase
{
    // VIOLATION: Manual ICommand wrapper fights source generator contracts
    public ICommand ClearAllCommand { get; } 
}

// ✅ GOOD: Source-generated RelayCommand and strict compiled binding contract
<!-- In XAML: <UserControl x:DataType="vm:PendingRequestsPanelViewModel"> -->
public partial class PendingRequestsPanelViewModel : ViewModelBase
{
    [RelayCommand]
    private async Task ClearAllAsync()
    {
        // Source generator automatically produces 'public IAsyncRelayCommand ClearAllCommand { get; }'
    }
}
```

### 3.7 Collection View Synchronization with Dispatcher Fallback ([VM-019])
```csharp
// ❌ BAD: Unconditional dispatcher access throws in test environments where SynchronizationContext is null
Peers = _view.ToNotifyCollectionChanged(SynchronizationContextCollectionEventDispatcher.Current);

// ✅ GOOD: Safe fallback preserves UI thread marshaling in app while enabling in-memory test execution
Peers = SynchronizationContext.Current != null
    ? _view.ToNotifyCollectionChanged(SynchronizationContextCollectionEventDispatcher.Current)
    : _view.ToNotifyCollectionChanged();

_view.ObserveRemove()
    .Subscribe(e => e.Value.View.Dispose())
    .AddTo(ref Bag);

Bag.Add(_view);
Bag.Add(Peers);
```

### 3.8 Root vs. Scoped DI Lifetime Boundary ([VM-020])
```csharp
// ❌ BAD: Root-resolved modal dialog injects a Scoped query service directly
public sealed partial class GroupCreationDialogViewModel : ViewModelBase
{
    public GroupCreationDialogViewModel(IPeerProfileQueryService scopedProfiles) { ... } // VIOLATION: ValidateScopes failure!
}

// ✅ GOOD: Reuse already-enriched UI State Service (or route scoped work via an action service)
public sealed partial class GroupCreationDialogViewModel : ViewModelBase
{
    public GroupCreationDialogViewModel(IConversationStateService conversationStateService) { ... }
}
```

---

## 4. Citations & Verified Sources

* **Repository Testing Directive**: [`source/unit-testing.md`](../../unit-testing.md). Authoritative project standard for robust unit testing, token economy, AAA structure, and the prohibition against testing compiler auto-properties.
* **CommunityToolkit.Mvvm Overview**: [Microsoft Learn – MVVM Toolkit](https://learn.microsoft.com/dotnet/communitytoolkit/mvvm/). Canonical reference for `ObservableObject`, `ObservableValidator`, `[ObservableProperty]`, and `[RelayCommand]` source generators.
* **CommunityToolkit Source Generators**: [Microsoft Learn – MVVM Source Generators](https://learn.microsoft.com/dotnet/communitytoolkit/mvvm/generators/observableproperty). Details `[NotifyPropertyChangedFor]` and `[NotifyCanExecuteChangedFor]` code generation.
* **Avalonia Headless Testing**: [Avalonia Documentation – Headless Testing](https://docs.avaloniaui.net/docs/concepts/headless). Specifies when to use standard in-memory tests vs `[AvaloniaTest]` / `[AvaloniaFact]` for dispatcher-bound views.
* **Martin Fowler – Mocks Aren't Stubs**: [MartinFowler.com – Mocks Aren't Stubs](https://martinfowler.com/articles/mocksArentStubs.html). Definitive architectural treatise establishing why state-based verification produces resilient test suites while interaction verification creates brittle tests.
* **Google Testing Best Practices**: [Google Testing Blog – Testing State vs. Testing Interactions](https://testing.googleblog.com/2013/03/testing-on-toilet-testing-state-not.html). Documents maintenance overhead and false test alarms caused by interaction mocking.
* **Microsoft Clean Architecture Guidelines**: [Common Web Application Architectures – Clean Architecture](https://learn.microsoft.com/dotnet/architecture/modern-web-apps-azure/common-web-application-architectures). Establishes UI-agnostic presentation layers and CQRS read model boundaries.

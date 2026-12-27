using v2rayN.Desktop.Base;

namespace v2rayN.Desktop.Views;

public partial class SubscriptionReviewWindow : WindowBase<SubscriptionReviewViewModel>
{
    public SubscriptionReviewWindow()
    {
        InitializeComponent();
        this.WhenAnyValue(v => v.ViewModel).Subscribe(vm => DataContext = vm);
    }
}

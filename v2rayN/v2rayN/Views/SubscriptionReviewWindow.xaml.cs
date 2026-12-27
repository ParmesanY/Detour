namespace v2rayN.Views;

public partial class SubscriptionReviewWindow
{
    public SubscriptionReviewWindow()
    {
        InitializeComponent();
        this.WhenAnyValue(v => v.ViewModel).Subscribe(vm =>
        {
            DataContext = vm;
            replacement.Visibility = vm?.NeedsReplacement == true ? Visibility.Visible : Visibility.Collapsed;
        });
    }
}

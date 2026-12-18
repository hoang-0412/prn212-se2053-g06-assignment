using System;
using System.Linq;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using BookStoreManagementSystem.Models;
using Microsoft.EntityFrameworkCore;

namespace BookStoreManagementSystem
{
    public partial class StoreHeaderControl : UserControl
    {
        public static readonly DependencyProperty ActiveNavProperty =
            DependencyProperty.Register(
                nameof(ActiveNav),
                typeof(string),
                typeof(StoreHeaderControl),
                new PropertyMetadata("Home", OnActiveNavChanged));

        public string ActiveNav
        {
            get => (string)GetValue(ActiveNavProperty);
            set => SetValue(ActiveNavProperty, value);
        }

        public event EventHandler? HomeClicked;
        public event EventHandler? CategoriesClicked;
        public event EventHandler? RentalsClicked;
        public event EventHandler? FeaturedClicked;
        public event EventHandler? PromotionsClicked;
        public event EventHandler? SearchClicked;
        public event EventHandler? CartClicked;

        public StoreHeaderControl()
        {
            InitializeComponent();
            Loaded += StoreHeaderControl_Loaded;
        }

        private static void OnActiveNavChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            if (d is StoreHeaderControl ctrl)
            {
                ctrl.SetActiveNav(e.NewValue as string ?? "");
            }
        }

        private void StoreHeaderControl_Loaded(object sender, RoutedEventArgs e)
        {
            SetActiveNav(ActiveNav);
            RefreshAuthAndCart();
        }

        public void SetActiveNav(string navKey)
        {
            var activeColor = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#4F46E5"));
            var inactiveColor = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#475569"));

            btnNavHome.Foreground = navKey == "Home" ? activeColor : inactiveColor;
            btnNavHome.FontWeight = navKey == "Home" ? FontWeights.Bold : FontWeights.SemiBold;
            indNavHome.Visibility = navKey == "Home" ? Visibility.Visible : Visibility.Collapsed;

            btnNavCategories.Foreground = navKey == "Categories" ? activeColor : inactiveColor;
            btnNavCategories.FontWeight = navKey == "Categories" ? FontWeights.Bold : FontWeights.SemiBold;
            indNavCategories.Visibility = navKey == "Categories" ? Visibility.Visible : Visibility.Collapsed;

            btnNavPromotions.Foreground = navKey == "Promotions" ? activeColor : inactiveColor;
            btnNavPromotions.FontWeight = navKey == "Promotions" ? FontWeights.Bold : FontWeights.SemiBold;
            indNavPromotions.Visibility = navKey == "Promotions" ? Visibility.Visible : Visibility.Collapsed;
        }

        public void RefreshAuthAndCart()
        {
            bool isLoggedIn = SessionManager.IsLoggedIn;
            txtDropdownUserName.Text = SessionManager.DisplayName;

            if (btnUserMenu.Template != null)
            {
                btnUserMenu.ApplyTemplate();
                if (btnUserMenu.Template.FindName("txtCurrentUserName", btnUserMenu) is TextBlock nameBlock)
                {
                    nameBlock.Text = SessionManager.DisplayName;
                }
            }

            gridUserMenu.Visibility = isLoggedIn ? Visibility.Visible : Visibility.Collapsed;
            btnOpenAdmin.Visibility = SessionManager.IsAdmin ? Visibility.Visible : Visibility.Collapsed;
            btnAuthAction.Visibility = isLoggedIn ? Visibility.Collapsed : Visibility.Visible;

            RefreshCartBadgeFromDb();
        }

        private void btnUserMenu_Click(object sender, RoutedEventArgs e)
        {
            popupUserMenu.IsOpen = !popupUserMenu.IsOpen;
        }

        public void SetCartCount(int count)
        {
            txtCartBadge.Text = count.ToString();
            badgeCartCount.Visibility = count > 0 ? Visibility.Visible : Visibility.Collapsed;
        }

        public void RefreshCartBadgeFromDb()
        {
            if (SessionManager.CurrentUser == null)
            {
                SetCartCount(0);
                return;
            }

            try
            {
                using var context = new BookStoreDbContext();
                var count = context.CartItems
                    .Where(ci => ci.Cart.UserId == SessionManager.CurrentUser.UserId)
                    .Sum(ci => (int?)ci.Quantity) ?? 0;
                SetCartCount(count);
            }
            catch
            {
                // Ignore if DB unavailable in designer
            }
        }

        private void NavigateToWindow(Window nextWindow)
        {
            var host = Window.GetWindow(this);
            nextWindow.Show();
            host?.Close();
        }

        private void btnNavHome_Click(object sender, RoutedEventArgs e)
        {
            if (HomeClicked != null)
            {
                HomeClicked.Invoke(this, EventArgs.Empty);
                return;
            }
            if (Window.GetWindow(this) is HomePage) return;
            NavigateToWindow(new HomePage());
        }

        private void btnNavCategories_Click(object sender, RoutedEventArgs e)
        {
            if (CategoriesClicked != null)
            {
                CategoriesClicked.Invoke(this, EventArgs.Empty);
                return;
            }
            if (Window.GetWindow(this) is BookListWindow) return;
            NavigateToWindow(new BookListWindow());
        }

        private void btnNavRentals_Click(object sender, RoutedEventArgs e)
        {
            if (RentalsClicked != null)
            {
                RentalsClicked.Invoke(this, EventArgs.Empty);
                return;
            }
            var home = new HomePage();
            NavigateToWindow(home);
        }

        private void btnNavFeatured_Click(object sender, RoutedEventArgs e)
        {
            if (FeaturedClicked != null)
            {
                FeaturedClicked.Invoke(this, EventArgs.Empty);
                return;
            }
            var home = new HomePage();
            NavigateToWindow(home);
        }

        public static void ShowActivePromotionsDialog()
        {
            try
            {
                using var context = new BookStoreDbContext();
                var now = DateTime.UtcNow;
                var activeVouchers = context.Vouchers
                    .AsNoTracking()
                    .Where(v => v.IsActive && v.StartAt <= now && v.ExpiryAt >= now && v.SavedCount < v.TotalQuantity)
                    .OrderByDescending(v => v.DiscountValue)
                    .ToList();

                if (!activeVouchers.Any())
                {
                    MessageBox.Show(
                        "Hiện tại chưa có mã khuyến mãi nào đang mở.\nVui lòng quay lại sau hoặc kiểm tra ví voucher trong Hồ Sơ Cá Nhân!",
                        "Chương Trình Khuyến Mãi",
                        MessageBoxButton.OK,
                        MessageBoxImage.Information);
                    return;
                }

                var sb = new StringBuilder();
                sb.AppendLine("🎁 ƯU ĐÃI ĐANG ÁP DỤNG TẠI G07 BOOKSTORE:\n");
                foreach (var v in activeVouchers)
                {
                    string discountText = v.DiscountType == "Percent"
                        ? $"Giảm {v.DiscountValue:N0}%"
                        : $"Giảm {v.DiscountValue:N0} đ";
                    int remaining = Math.Max(0, v.TotalQuantity - v.SavedCount);
                    sb.AppendLine($"• Mã {v.Code} ({v.Name}): {discountText} • Còn {remaining} lượt • HSD: {v.ExpiryAt.ToLocalTime():dd/MM/yyyy}");
                }
                sb.AppendLine("\nNhập mã trực tiếp tại màn hình Giỏ Hàng & Thanh Toán!");

                MessageBox.Show(sb.ToString(), "Chương Trình Khuyến Mãi", MessageBoxButton.OK, MessageBoxImage.Information);
            }
            catch
            {
                MessageBox.Show(
                    "Không thể tải danh sách khuyến mãi từ CSDL. Vui lòng thử lại sau!",
                    "Chương Trình Khuyến Mãi",
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);
            }
        }

        private void btnNavPromotions_Click(object sender, RoutedEventArgs e)
        {
            if (PromotionsClicked != null)
            {
                PromotionsClicked.Invoke(this, EventArgs.Empty);
                return;
            }
            ShowActivePromotionsDialog();
        }

        private void btnToggleSearch_Click(object sender, RoutedEventArgs e)
        {
            if (SearchClicked != null)
            {
                SearchClicked.Invoke(this, EventArgs.Empty);
                return;
            }
            if (Window.GetWindow(this) is BookListWindow) return;
            NavigateToWindow(new BookListWindow());
        }

        private void btnOpenCart_Click(object sender, RoutedEventArgs e)
        {
            if (CartClicked != null)
            {
                CartClicked.Invoke(this, EventArgs.Empty);
                return;
            }
            if (Window.GetWindow(this) is CartCheckoutWindow) return;
            if (!SessionManager.RequireLogin(Window.GetWindow(this))) return;
            RefreshAuthAndCart();
            NavigateToWindow(new CartCheckoutWindow());
        }

        private void btnOpenMyOrders_Click(object sender, RoutedEventArgs e)
        {
            popupUserMenu.IsOpen = false;
            if (Window.GetWindow(this) is CustomerOrdersWindow) return;
            if (!SessionManager.RequireLogin(Window.GetWindow(this))) return;
            RefreshAuthAndCart();
            NavigateToWindow(new CustomerOrdersWindow());
        }

        private void btnOpenProfile_Click(object sender, RoutedEventArgs e)
        {
            popupUserMenu.IsOpen = false;
            if (Window.GetWindow(this) is UserProfileWindow) return;
            if (!SessionManager.RequireLogin(Window.GetWindow(this))) return;
            RefreshAuthAndCart();
            NavigateToWindow(new UserProfileWindow("Home"));
        }

        private void btnOpenAdmin_Click(object sender, RoutedEventArgs e)
        {
            popupUserMenu.IsOpen = false;
            if (!SessionManager.IsAdmin) return;
            if (Window.GetWindow(this) is AdminDashboardWindow) return;
            NavigateToWindow(new AdminDashboardWindow());
        }

        private void btnAuthAction_Click(object sender, RoutedEventArgs e)
        {
            popupUserMenu.IsOpen = false;
            SessionManager.Logout();
            NavigateToWindow(new LoginWindow());
        }
    }
}

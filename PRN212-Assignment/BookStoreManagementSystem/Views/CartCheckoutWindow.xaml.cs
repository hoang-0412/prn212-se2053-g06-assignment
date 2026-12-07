using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using BookStoreManagementSystem.Models;
using BookStoreManagementSystem.ViewModels;
using Microsoft.EntityFrameworkCore;
using Microsoft.Win32;

namespace BookStoreManagementSystem
{
    public partial class CartCheckoutWindow : Window
    {
        private readonly ObservableCollection<CartItemViewModel> _cartItems = new();
        private readonly ObservableCollection<VoucherWalletViewModel> _savedVouchers = new();
        private readonly ObservableCollection<VoucherAdminViewModel> _quickVouchers = new();
        private readonly Dictionary<int, int> _bookStockMap = new();
        private string _appliedVoucher = string.Empty;
        private string _lastInvoiceText = string.Empty;
        private string _lastOrderCode = string.Empty;

        public CartCheckoutWindow()
        {
            InitializeComponent();
            icCartItems.ItemsSource = _cartItems;
            cbSavedVouchers.ItemsSource = _savedVouchers;
            icQuickVouchers.ItemsSource = _quickVouchers;
            Loaded += CartCheckoutWindow_Loaded;
        }

        private void CartCheckoutWindow_Loaded(object sender, RoutedEventArgs e)
        {
            if (!EnsureUserSession())
            {
                var homeWin = new HomePage();
                homeWin.Show();
                Close();
                return;
            }
            LoadCartFromDatabase();
        }

        private bool EnsureUserSession()
        {
            if (!SessionManager.RequireLogin(this)) return false;

            headerControl?.RefreshAuthAndCart();

            if (SessionManager.CurrentUser != null)
            {
                txtRecipientName.Text = SessionManager.CurrentUser.FullName;
                txtRecipientPhone.Text = SessionManager.CurrentUser.PhoneNumber ?? string.Empty;
                txtShippingAddress.Text = SessionManager.CurrentUser.Address ?? string.Empty;
            }
            return true;
        }

        private void LoadCartFromDatabase()
        {
            _cartItems.Clear();
            _bookStockMap.Clear();

            if (SessionManager.CurrentUser == null)
            {
                RecalculateSummary();
                return;
            }

            try
            {
                using var context = new BookStoreDbContext();
                HomePage.EnsureValidBookCoversInDatabase(context);

                var cart = context.Carts
                    .AsNoTracking()
                    .Include(c => c.CartItems)
                        .ThenInclude(ci => ci.Book)
                            .ThenInclude(b => b.BookImages)
                    .FirstOrDefault(c => c.UserId == SessionManager.CurrentUser.UserId);

                if (cart != null)
                {
                    foreach (var ci in cart.CartItems)
                    {
                        if (ci.Book == null) continue;

                        _bookStockMap[ci.BookId] = ci.Book.StockQuantity;
                        bool isRent = string.Equals(ci.Book.BookStatus, "Cho thuê", StringComparison.OrdinalIgnoreCase);
                        int rentDays = isRent
                            ? SessionManager.GetCartRentalDays(SessionManager.CurrentUser.UserId, ci.BookId, 7)
                            : 0;
                        decimal rentPrice = isRent
                            ? BookCardViewModel.CalculateRentalPrice(ci.Book.Price, rentDays)
                            : ci.Book.Price;

                        var coverBytes = ci.Book.BookImages.FirstOrDefault(i => i.IsCover)?.ImageData
                                         ?? ci.Book.BookImages.FirstOrDefault()?.ImageData;

                        _cartItems.Add(new CartItemViewModel
                        {
                            BookId = ci.BookId,
                            Title = ci.Book.Title,
                            OriginalBookPrice = ci.Book.Price,
                            UnitPrice = rentPrice,
                            Quantity = ci.Quantity,
                            OrderType = isRent ? "Thuê" : "Mua",
                            RentalDays = rentDays,
                            IsForRent = isRent,
                            CoverImage = BookCardViewModel.LoadImageSafe(coverBytes)
                        });
                    }
                }

                LoadQuickVouchers(context);
                LoadSavedVouchers(context);
                RecalculateSummary();
            }
            catch (Exception ex)
            {
                MessageBox.Show($"Không thể tải giỏ hàng:\n{ex.Message}", "Lỗi CSDL", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private void SyncCartToDatabase()
        {
            if (SessionManager.CurrentUser == null) return;

            try
            {
                using var context = new BookStoreDbContext();
                var cart = context.Carts
                    .Include(c => c.CartItems)
                    .FirstOrDefault(c => c.UserId == SessionManager.CurrentUser.UserId);

                if (cart == null)
                {
                    cart = new Cart
                    {
                        UserId = SessionManager.CurrentUser.UserId,
                        CreatedAt = DateTime.UtcNow,
                        UpdatedAt = DateTime.UtcNow
                    };
                    context.Carts.Add(cart);
                    context.SaveChanges();
                }

                context.CartItems.RemoveRange(cart.CartItems);
                context.SaveChanges();

                foreach (var group in _cartItems.GroupBy(i => i.BookId))
                {
                    context.CartItems.Add(new CartItem
                    {
                        CartId = cart.CartId,
                        BookId = group.Key,
                        Quantity = group.Sum(x => x.Quantity),
                        AddedAt = DateTime.UtcNow
                    });
                }

                cart.UpdatedAt = DateTime.UtcNow;
                context.SaveChanges();
            }
            catch
            {
            }
        }

        private void RecalculateSummary()
        {
            int totalQty = _cartItems.Sum(i => i.Quantity);
            txtCartHeaderCount.Text = $"🛒 Giỏ Hàng Của Bạn ({totalQty} sản phẩm)";
            panelEmptyCart.Visibility = _cartItems.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            btnPlaceOrder.IsEnabled = _cartItems.Count > 0;

            decimal subtotal = _cartItems.Sum(i => i.SubTotal);
            decimal shipping = _cartItems.Count > 0 ? 25000m : 0m;
            decimal discount = 0m;

            string code = _appliedVoucher.ToUpperInvariant();
            if (subtotal > 0 && !string.IsNullOrEmpty(code) && SessionManager.CurrentUser != null)
            {
                using var context = new BookStoreDbContext();
                if (TryResolveValidUserVoucher(context, SessionManager.CurrentUser.UserId, code, out var voucher, out _, out _))
                {
                    discount = CalculateVoucherDiscount(voucher!, subtotal, shipping);
                    txtSummaryDiscountLabel.Text = $"Giảm giá ({voucher!.Code}):";
                }
                else
                {
                    txtSummaryDiscountLabel.Text = "Voucher hết hạn hoặc đã hết lượt:";
                }
            }
            else
            {
                txtSummaryDiscountLabel.Text = "Giảm giá Voucher:";
            }

            decimal finalTotal = Math.Max(0m, subtotal + shipping - discount);

            txtSummarySubtotal.Text = $"{subtotal:N0} đ";
            txtSummaryShipping.Text = $"{shipping:N0} đ";
            txtSummaryDiscount.Text = $"-{discount:N0} đ";
            txtSummaryFinalTotal.Text = $"{finalTotal:N0} đ";

            icCartItems.Items.Refresh();
            headerControl?.SetCartCount(totalQty);
        }

        // ==================== ITEM ACTIONS & MODE SWITCHING ====================
        private void btnSwitchItemToBuy_Click(object sender, RoutedEventArgs e)
        {
            if (sender is Button btn && btn.Tag is CartItemViewModel item)
            {
                if (item.IsForRent) return;
                item.OrderType = "Mua";
                item.RentalDays = 0;
                item.UnitPrice = item.OriginalBookPrice;
                RecalculateSummary();
            }
        }

        private void btnSwitchItemToRent7_Click(object sender, RoutedEventArgs e)
        {
            if (sender is Button btn && btn.Tag is CartItemViewModel item)
            {
                if (item.IsForSale) return;
                item.OrderType = "Thuê";
                item.RentalDays = 7;
                item.UnitPrice = BookCardViewModel.CalculateRentalPrice(item.OriginalBookPrice, 7);
                if (SessionManager.CurrentUser != null)
                    SessionManager.SetCartRentalDays(SessionManager.CurrentUser.UserId, item.BookId, 7);
                RecalculateSummary();
            }
        }

        private void btnSwitchItemToRent14_Click(object sender, RoutedEventArgs e)
        {
            if (sender is Button btn && btn.Tag is CartItemViewModel item)
            {
                if (item.IsForSale) return;
                item.OrderType = "Thuê";
                item.RentalDays = 14;
                item.UnitPrice = BookCardViewModel.CalculateRentalPrice(item.OriginalBookPrice, 14);
                if (SessionManager.CurrentUser != null)
                    SessionManager.SetCartRentalDays(SessionManager.CurrentUser.UserId, item.BookId, 14);
                RecalculateSummary();
            }
        }

        private void btnSwitchItemToRent30_Click(object sender, RoutedEventArgs e)
        {
            if (sender is Button btn && btn.Tag is CartItemViewModel item)
            {
                if (item.IsForSale) return;
                item.OrderType = "Thuê";
                item.RentalDays = 30;
                item.UnitPrice = BookCardViewModel.CalculateRentalPrice(item.OriginalBookPrice, 30);
                if (SessionManager.CurrentUser != null)
                    SessionManager.SetCartRentalDays(SessionManager.CurrentUser.UserId, item.BookId, 30);
                RecalculateSummary();
            }
        }

        private void btnDecreaseItem_Click(object sender, RoutedEventArgs e)
        {
            if (sender is Button btn && btn.Tag is CartItemViewModel item)
            {
                if (item.Quantity > 1)
                {
                    item.Quantity--;
                }
                else
                {
                    _cartItems.Remove(item);
                    if (SessionManager.CurrentUser != null)
                        SessionManager.RemoveCartRentalDays(SessionManager.CurrentUser.UserId, item.BookId);
                }
                SyncCartToDatabase();
                RecalculateSummary();
            }
        }

        private void btnIncreaseItem_Click(object sender, RoutedEventArgs e)
        {
            if (sender is Button btn && btn.Tag is CartItemViewModel item)
            {
                int maxStock = _bookStockMap.GetValueOrDefault(item.BookId, 99);
                if (item.Quantity < maxStock)
                {
                    item.Quantity++;
                    SyncCartToDatabase();
                    RecalculateSummary();
                }
                else
                {
                    MessageBox.Show("Hiện chúng tôi chưa thể cung cấp đủ số lượng bạn yêu cầu", "Thông báo", MessageBoxButton.OK, MessageBoxImage.Information);
                }
            }
        }

        private void btnRemoveItem_Click(object sender, RoutedEventArgs e)
        {
            if (sender is Button btn && btn.Tag is CartItemViewModel item)
            {
                _cartItems.Remove(item);
                if (SessionManager.CurrentUser != null)
                    SessionManager.RemoveCartRentalDays(SessionManager.CurrentUser.UserId, item.BookId);
                SyncCartToDatabase();
                RecalculateSummary();
            }
        }

        private void btnClearCart_Click(object sender, RoutedEventArgs e)
        {
            if (_cartItems.Count == 0) return;
            if (MessageBox.Show("Bạn có chắc chắn muốn xóa toàn bộ sản phẩm trong giỏ hàng?", "Xác nhận", MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes)
            {
                _cartItems.Clear();
                if (SessionManager.CurrentUser != null)
                    SessionManager.ClearCartRentalDays(SessionManager.CurrentUser.UserId);
                SyncCartToDatabase();
                RecalculateSummary();
            }
        }

        // ==================== VOUCHER & PAYMENT ====================
        private void LoadQuickVouchers(BookStoreDbContext context)
        {
            _quickVouchers.Clear();
            var now = DateTime.UtcNow;
            var userId = SessionManager.CurrentUser?.UserId ?? 0;

            var active = context.Vouchers
                .AsNoTracking()
                .Where(v => v.IsActive && v.StartAt <= now && v.ExpiryAt >= now)
                .OrderByDescending(v => v.DiscountValue)
                .ToList();

            var userUsageMap = userId > 0
                ? context.UserVouchers.AsNoTracking()
                    .Where(uv => uv.UserId == userId)
                    .ToDictionary(uv => uv.VoucherId, uv => uv.UsageCount)
                : new Dictionary<int, int>();

            foreach (var v in active)
            {
                bool alreadySaved = userUsageMap.TryGetValue(v.VoucherId, out int usedCount);
                if (alreadySaved && usedCount >= v.MaxUsagePerUser) continue;
                if (!alreadySaved && v.SavedCount >= v.TotalQuantity) continue;

                _quickVouchers.Add(new VoucherAdminViewModel
                {
                    VoucherId = v.VoucherId,
                    Name = v.Name,
                    Code = v.Code,
                    DiscountType = v.DiscountType,
                    DiscountValue = v.DiscountValue,
                    StartAt = v.StartAt,
                    ExpiryAt = v.ExpiryAt,
                    MaxUsagePerUser = v.MaxUsagePerUser,
                    TotalQuantity = v.TotalQuantity,
                    SavedCount = v.SavedCount,
                    UsedCount = v.UsedCount,
                    IsActive = v.IsActive
                });
            }

            if (txtNoQuickVouchers != null)
            {
                txtNoQuickVouchers.Visibility = _quickVouchers.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            }
        }

        private static bool TryResolveValidUserVoucher(
            BookStoreDbContext context,
            int userId,
            string code,
            out Voucher? voucher,
            out UserVoucher? userVoucher,
            out string errorMessage)
        {
            voucher = null;
            userVoucher = null;
            errorMessage = string.Empty;

            if (string.IsNullOrWhiteSpace(code)) return false;

            var now = DateTime.UtcNow;
            var resolvedVoucher = context.Vouchers.FirstOrDefault(v => v.Code == code);
            voucher = resolvedVoucher;
            if (resolvedVoucher == null || !resolvedVoucher.IsActive || resolvedVoucher.StartAt > now || resolvedVoucher.ExpiryAt < now)
            {
                errorMessage = "Mã voucher không tồn tại, chưa bắt đầu hoặc đã hết hạn.";
                return false;
            }

            userVoucher = context.UserVouchers.FirstOrDefault(uv => uv.UserId == userId && uv.VoucherId == resolvedVoucher.VoucherId);
            if (userVoucher == null)
            {
                errorMessage = "Bạn chưa lưu voucher này.";
                return false;
            }

            if (userVoucher.UsageCount >= resolvedVoucher.MaxUsagePerUser)
            {
                errorMessage = "Bạn đã sử dụng hết lượt cho phép của voucher này.";
                return false;
            }

            return true;
        }

        private void LoadSavedVouchers(BookStoreDbContext context)
        {
            _savedVouchers.Clear();
            if (SessionManager.CurrentUser == null) return;

            var now = DateTime.UtcNow;
            var vouchers = context.UserVouchers
                .AsNoTracking()
                .Include(uv => uv.Voucher)
                .Where(uv => uv.UserId == SessionManager.CurrentUser.UserId && uv.Voucher.IsActive && uv.Voucher.StartAt <= now && uv.Voucher.ExpiryAt >= now && uv.UsageCount < uv.Voucher.MaxUsagePerUser)
                .OrderByDescending(uv => uv.Voucher.DiscountValue)
                .ToList();

            foreach (var item in vouchers)
            {
                _savedVouchers.Add(new VoucherWalletViewModel
                {
                    VoucherId = item.VoucherId, Name = item.Voucher.Name, Code = item.Voucher.Code,
                    DiscountType = item.Voucher.DiscountType, DiscountValue = item.Voucher.DiscountValue,
                    ExpiryAt = item.Voucher.ExpiryAt, UsageCount = item.UsageCount,
                    MaxUsagePerUser = item.Voucher.MaxUsagePerUser
                });
            }

            if (_savedVouchers.Count > 0 && string.IsNullOrEmpty(_appliedVoucher))
            {
                cbSavedVouchers.SelectedIndex = 0;
                _appliedVoucher = _savedVouchers[0].Code;
                txtVoucherCode.Text = _appliedVoucher;
            }
            else if (_savedVouchers.Count == 0)
            {
                cbSavedVouchers.SelectedIndex = -1;
            }
        }

        private static decimal CalculateVoucherDiscount(Voucher voucher, decimal subtotal, decimal shipping)
        {
            decimal discount = voucher.DiscountType == "Percent"
                ? Math.Round(subtotal * voucher.DiscountValue / 100m / 1000m, 0) * 1000m
                : voucher.DiscountValue;
            return Math.Min(discount, subtotal + shipping);
        }

        private void cbSavedVouchers_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (cbSavedVouchers.SelectedItem is VoucherWalletViewModel voucher)
            {
                txtVoucherCode.Text = voucher.Code;
                _appliedVoucher = voucher.Code;
                RecalculateSummary();
            }
        }

        private void btnQuickVoucher_Click(object sender, RoutedEventArgs e)
        {
            if (sender is Button btn && btn.Tag is string code)
            {
                txtVoucherCode.Text = code;
                btnApplyVoucher_Click(sender, e);
            }
        }

        private void btnApplyVoucher_Click(object sender, RoutedEventArgs e)
        {
            var code = txtVoucherCode.Text.Trim().ToUpperInvariant();
            if (string.IsNullOrEmpty(code))
            {
                _appliedVoucher = string.Empty;
                RecalculateSummary();
                return;
            }

            try
            {
                using var context = new BookStoreDbContext();
                if (SessionManager.CurrentUser == null) return;
                int userId = SessionManager.CurrentUser.UserId;
                var now = DateTime.UtcNow;

                var voucher = context.Vouchers.FirstOrDefault(v => v.Code == code);
                if (voucher == null || !voucher.IsActive || voucher.StartAt > now || voucher.ExpiryAt < now)
                {
                    _appliedVoucher = string.Empty;
                    RecalculateSummary();
                    MessageBox.Show("Mã voucher không tồn tại, chưa đến hạn hoặc đã hết hạn.", "Voucher không hợp lệ", MessageBoxButton.OK, MessageBoxImage.Warning);
                    return;
                }

                var saved = context.UserVouchers.FirstOrDefault(uv => uv.UserId == userId && uv.VoucherId == voucher.VoucherId);
                if (saved != null)
                {
                    if (saved.UsageCount >= voucher.MaxUsagePerUser)
                    {
                        _appliedVoucher = string.Empty;
                        RecalculateSummary();
                        MessageBox.Show("Bạn đã sử dụng hết số lượt cho phép của voucher này!", "Hết lượt sử dụng", MessageBoxButton.OK, MessageBoxImage.Warning);
                        return;
                    }
                }
                else
                {
                    if (voucher.SavedCount >= voucher.TotalQuantity)
                    {
                        _appliedVoucher = string.Empty;
                        RecalculateSummary();
                        MessageBox.Show("Voucher này đã hết số lượng có thể lưu.", "Voucher đã hết lượt", MessageBoxButton.OK, MessageBoxImage.Warning);
                        return;
                    }

                    context.UserVouchers.Add(new UserVoucher { UserId = userId, VoucherId = voucher.VoucherId, SavedAt = now });
                    voucher.SavedCount++;
                    context.SaveChanges();
                }

                _appliedVoucher = voucher.Code;
                LoadQuickVouchers(context);
                LoadSavedVouchers(context);
                RecalculateSummary();
                MessageBox.Show($"🎟️ Đã áp dụng voucher '{voucher.Code}' thành công!", "Áp mã thành công", MessageBoxButton.OK, MessageBoxImage.Information);
            }
            catch (Exception ex)
            {
                MessageBox.Show($"Không thể áp dụng voucher:\n{ex.Message}", "Lỗi CSDL", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private void cbPaymentMethod_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (borderQrTransferInfo == null) return;
            var method = (cbPaymentMethod.SelectedItem as ComboBoxItem)?.Content?.ToString() ?? "";
            borderQrTransferInfo.Visibility = method.Contains("VietQR", StringComparison.OrdinalIgnoreCase)
                ? Visibility.Visible
                : Visibility.Collapsed;
        }

        private void btnPlaceOrder_Click(object sender, RoutedEventArgs e)
        {
            if (_cartItems.Count == 0 || SessionManager.CurrentUser == null) return;

            var recipient = txtRecipientName.Text.Trim();
            var phone = txtRecipientPhone.Text.Trim();
            var address = txtShippingAddress.Text.Trim();
            var note = txtOrderNote.Text.Trim();

            if (string.IsNullOrEmpty(recipient) || string.IsNullOrEmpty(phone) || string.IsNullOrEmpty(address))
            {
                MessageBox.Show("Vui lòng điền đầy đủ Họ tên người nhận, Số điện thoại và Địa chỉ nhận sách!", "Thiếu thông tin giao hàng", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            try
            {
                using var context = new BookStoreDbContext();
                int userId = SessionManager.CurrentUser.UserId;

                // Kiểm tra tồn kho (gộp theo BookId)
                foreach (var group in _cartItems.GroupBy(i => i.BookId))
                {
                    var dbBook = context.Books.FirstOrDefault(b => b.BookId == group.Key);
                    int requiredQty = group.Sum(x => x.Quantity);
                    if (dbBook == null || dbBook.StockQuantity < requiredQty)
                    {
                        MessageBox.Show("Hiện chúng tôi chưa thể cung cấp đủ số lượng bạn yêu cầu", "Thông báo", MessageBoxButton.OK, MessageBoxImage.Warning);
                        return;
                    }
                }

                decimal subtotal = _cartItems.Sum(i => i.SubTotal);
                decimal shipping = 25000m;
                decimal discount = 0m;
                string code = _appliedVoucher.ToUpperInvariant();
                Voucher? appliedVoucher = null;
                UserVoucher? appliedUserVoucher = null;
                if (!string.IsNullOrEmpty(code))
                {
                    if (TryResolveValidUserVoucher(context, userId, code, out appliedVoucher, out appliedUserVoucher, out _))
                    {
                        discount = CalculateVoucherDiscount(appliedVoucher!, subtotal, shipping);
                    }
                    else
                    {
                        appliedVoucher = null;
                        appliedUserVoucher = null;
                        _appliedVoucher = string.Empty;
                        code = string.Empty;
                    }
                }

                decimal finalTotal = Math.Max(0m, subtotal + shipping - discount);
                var buyItems = _cartItems.Where(i => i.OrderType != "Thuê").ToList();
                var rentItems = _cartItems.Where(i => i.OrderType == "Thuê").ToList();
                bool hasBuy = buyItems.Any();
                bool hasRental = rentItems.Any();

                var paymentMethod = (cbPaymentMethod.SelectedItem as ComboBoxItem)?.Content?.ToString() ?? "Tiền mặt khi nhận hàng (COD)";
                bool isOnlinePaid = !paymentMethod.Contains("COD", StringComparison.OrdinalIgnoreCase);
                string payStatus = isOnlinePaid ? "Paid" : "Unpaid";

                var createdOrdersInfo = new List<string>();
                string primaryOrderCode = string.Empty;
                string invoiceStatusText = string.Empty;

                if (hasBuy && hasRental)
                {
                    decimal buyGross = buyItems.Sum(i => i.SubTotal) + shipping;
                    decimal rentGross = rentItems.Sum(i => i.SubTotal);
                    decimal totalGross = buyGross + rentGross;
                    decimal buyDiscount = totalGross > 0
                        ? Math.Min(buyGross, Math.Round(discount * buyGross / totalGross, 0))
                        : 0m;
                    decimal rentDiscount = Math.Min(rentGross, Math.Max(0m, discount - buyDiscount));

                    string buyAddress = string.IsNullOrEmpty(note) ? address : $"{address} (Ghi chú: {note})";
                    var buyOrder = new Order
                    {
                        UserId = userId,
                        TotalAmount = Math.Max(0m, buyGross - buyDiscount),
                        OrderStatus = "Pending",
                        ShippingAddress = OrderViewModel.SafeTruncate(buyAddress, 255),
                        RecipientPhone = OrderViewModel.SafeTruncate(phone, 20),
                        PaymentMethod = OrderViewModel.SafeTruncate(paymentMethod, 50),
                        PaymentStatus = payStatus,
                        CreatedAt = DateTime.UtcNow
                    };
                    context.Orders.Add(buyOrder);
                    context.SaveChanges();

                    foreach (var item in buyItems)
                    {
                        context.OrderItems.Add(new OrderItem
                        {
                            OrderId = buyOrder.OrderId,
                            BookId = item.BookId,
                            Quantity = item.Quantity,
                            UnitPrice = item.UnitPrice
                        });
                        var dbBook = context.Books.FirstOrDefault(b => b.BookId == item.BookId);
                        if (dbBook != null) dbBook.StockQuantity = Math.Max(0, dbBook.StockQuantity - item.Quantity);
                    }

                    int maxRentalDays = rentItems.Max(i => i.RentalDays);
                    string rentAddr = $"[THUÊ {maxRentalDays} NGÀY - Hạn trả: {DateTime.Now.AddDays(maxRentalDays):dd/MM/yyyy}] {address}";
                    if (!string.IsNullOrEmpty(note)) rentAddr += $" (Ghi chú: {note})";
                    string shortRentMethod = paymentMethod.Contains("COD", StringComparison.OrdinalIgnoreCase)
                        ? $"COD - Thuê sách ({maxRentalDays} ngày)"
                        : $"Online - Thuê sách ({maxRentalDays} ngày)";

                    var rentOrder = new Order
                    {
                        UserId = userId,
                        TotalAmount = Math.Max(0m, rentGross - rentDiscount),
                        OrderStatus = "Renting",
                        ShippingAddress = OrderViewModel.SafeTruncate(rentAddr, 255),
                        RecipientPhone = OrderViewModel.SafeTruncate(phone, 20),
                        PaymentMethod = OrderViewModel.SafeTruncate(shortRentMethod, 50),
                        PaymentStatus = payStatus,
                        CreatedAt = DateTime.UtcNow
                    };
                    context.Orders.Add(rentOrder);
                    context.SaveChanges();

                    foreach (var item in rentItems)
                    {
                        context.OrderItems.Add(new OrderItem
                        {
                            OrderId = rentOrder.OrderId,
                            BookId = item.BookId,
                            Quantity = item.Quantity,
                            UnitPrice = item.UnitPrice
                        });
                        var dbBook = context.Books.FirstOrDefault(b => b.BookId == item.BookId);
                        if (dbBook != null) dbBook.StockQuantity = Math.Max(0, dbBook.StockQuantity - item.Quantity);
                    }

                    primaryOrderCode = $"ORD-{buyOrder.OrderId:D4}_ORD-{rentOrder.OrderId:D4}";
                    createdOrdersInfo.Add($"#ORD-{buyOrder.OrderId:D4} (Đơn Mua)");
                    createdOrdersInfo.Add($"#ORD-{rentOrder.OrderId:D4} (Đơn Thuê)");
                    invoiceStatusText = $"Tách 2 đơn: #{buyOrder.OrderId:D4} (Chờ xác nhận) & #{rentOrder.OrderId:D4} (Đang thuê)";
                }
                else
                {
                    int maxRentalDays = hasRental ? rentItems.Max(i => i.RentalDays) : 0;
                    string fullShippingAddress = hasRental
                        ? $"[THUÊ {maxRentalDays} NGÀY - Hạn trả: {DateTime.Now.AddDays(maxRentalDays):dd/MM/yyyy}] {address}"
                        : address;
                    if (!string.IsNullOrEmpty(note))
                    {
                        fullShippingAddress += $" (Ghi chú: {note})";
                    }

                    var newOrder = new Order
                    {
                        UserId = userId,
                        TotalAmount = finalTotal,
                        OrderStatus = hasRental ? "Renting" : "Pending",
                        ShippingAddress = OrderViewModel.SafeTruncate(fullShippingAddress, 255),
                        RecipientPhone = OrderViewModel.SafeTruncate(phone, 20),
                        PaymentMethod = OrderViewModel.SafeTruncate(paymentMethod, 50),
                        PaymentStatus = payStatus,
                        CreatedAt = DateTime.UtcNow
                    };

                    context.Orders.Add(newOrder);
                    context.SaveChanges();

                    foreach (var item in _cartItems)
                    {
                        context.OrderItems.Add(new OrderItem
                        {
                            OrderId = newOrder.OrderId,
                            BookId = item.BookId,
                            Quantity = item.Quantity,
                            UnitPrice = item.UnitPrice
                        });

                        var dbBook = context.Books.FirstOrDefault(b => b.BookId == item.BookId);
                        if (dbBook != null)
                        {
                            dbBook.StockQuantity = Math.Max(0, dbBook.StockQuantity - item.Quantity);
                        }
                    }

                    primaryOrderCode = $"ORD-{newOrder.OrderId:D4}";
                    createdOrdersInfo.Add($"#{primaryOrderCode}");
                    invoiceStatusText = $"Mã đơn hàng: #{primaryOrderCode} • Trạng thái: {(hasRental ? "Đang thuê sách" : "Chờ xác nhận")}";
                }

                if (appliedVoucher != null && appliedUserVoucher != null)
                {
                    appliedUserVoucher.UsageCount++;
                    appliedUserVoucher.LastUsedAt = DateTime.UtcNow;
                    appliedVoucher.UsedCount++;
                }

                // Xóa giỏ hàng trong DB
                var dbCart = context.Carts.Include(c => c.CartItems).FirstOrDefault(c => c.UserId == userId);
                if (dbCart != null)
                {
                    context.CartItems.RemoveRange(dbCart.CartItems);
                }

                context.SaveChanges();
                SessionManager.ClearCartRentalDays(userId);

                // Tạo nội dung hóa đơn điện tử
                _lastOrderCode = primaryOrderCode;
                var sb = new StringBuilder();
                sb.AppendLine("================================================");
                sb.AppendLine($"        HÓA ĐƠN ĐIỆN TỬ BOOKSTORE ({string.Join(" & ", createdOrdersInfo)})");
                sb.AppendLine("================================================");
                sb.AppendLine($"Ngày lập:       {DateTime.Now:dd/MM/yyyy HH:mm}");
                sb.AppendLine($"Khách hàng:     {recipient} ({phone})");
                sb.AppendLine($"Địa chỉ nhận:   {address}");
                sb.AppendLine($"Thanh toán:     {paymentMethod} ({payStatus})");
                sb.AppendLine("------------------------------------------------");
                foreach (var item in _cartItems)
                {
                    sb.AppendLine($"• {item.Title} [{item.TypeBadgeText}]");
                    sb.AppendLine($"  SL: {item.Quantity} x {item.UnitPrice:N0} đ = {item.SubTotal:N0} đ");
                }
                sb.AppendLine("------------------------------------------------");
                sb.AppendLine($"Tạm tính:       {subtotal:N0} đ");
                sb.AppendLine($"Phí vận chuyển: {shipping:N0} đ");
                sb.AppendLine($"Giảm giá:      -{discount:N0} đ");
                sb.AppendLine($"TỔNG CỘNG:      {finalTotal:N0} đ");
                sb.AppendLine("================================================");

                _lastInvoiceText = sb.ToString();
                txtInvoiceOrderCode.Text = invoiceStatusText;
                txtInvoiceContent.Text = _lastInvoiceText;

                _cartItems.Clear();
                _appliedVoucher = string.Empty;
                txtVoucherCode.Text = string.Empty;
                LoadQuickVouchers(context);
                LoadSavedVouchers(context);
                RecalculateSummary();

                gridInvoiceModal.Visibility = Visibility.Visible;
            }
            catch (Exception ex)
            {
                MessageBox.Show($"Lỗi khi tạo đơn hàng:\n{ex.Message}", "Lỗi CSDL", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private void btnExportInvoiceFile_Click(object sender, RoutedEventArgs e)
        {
            if (string.IsNullOrEmpty(_lastInvoiceText)) return;

            var dlg = new SaveFileDialog
            {
                Title = "Lưu hóa đơn điện tử BookStore",
                Filter = "Text Invoice (*.txt)|*.txt",
                FileName = $"HoaDon_{_lastOrderCode}_{DateTime.Now:yyyyMMdd_HHmm}.txt"
            };

            if (dlg.ShowDialog() == true)
            {
                File.WriteAllText(dlg.FileName, _lastInvoiceText, Encoding.UTF8);
                MessageBox.Show($"💾 Đã xuất hóa đơn ra file thành công:\n{dlg.FileName}", "Xuất hóa đơn", MessageBoxButton.OK, MessageBoxImage.Information);
            }
        }

        private void btnCloseInvoiceModal_Click(object sender, RoutedEventArgs e)
        {
            gridInvoiceModal.Visibility = Visibility.Collapsed;
        }

        // ==================== NAVIGATION ====================
        private void btnGoHome_Click(object sender, RoutedEventArgs e)
        {
            var homeWin = new HomePage();
            homeWin.Show();
            Close();
        }

        private void btnGoBookList_Click(object sender, RoutedEventArgs e)
        {
            var listWin = new BookListWindow();
            listWin.Show();
            Close();
        }

        private void btnGoMyOrders_Click(object sender, RoutedEventArgs e)
        {
            var ordersWin = new CustomerOrdersWindow();
            ordersWin.Show();
            Close();
        }

        private void btnGoProfile_Click(object sender, RoutedEventArgs e)
        {
            var profileWin = new UserProfileWindow("Home");
            profileWin.Show();
            Close();
        }

        private void btnLogout_Click(object sender, RoutedEventArgs e)
        {
            SessionManager.Logout();
            var loginWin = new LoginWindow();
            loginWin.Show();
            Close();
        }
    }
}


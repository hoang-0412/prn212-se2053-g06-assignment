using System;
using System.Collections.Generic;
using System.Windows;
using BookStoreManagementSystem.Models;

namespace BookStoreManagementSystem
{
    public static class SessionManager
    {
        private static readonly Dictionary<(int UserId, int BookId), int> _cartRentalDays = new();

        public static User? CurrentUser { get; set; }

        public static bool IsActiveUser =>
            CurrentUser != null &&
            !string.Equals(CurrentUser.UserStatus, "deActive", StringComparison.OrdinalIgnoreCase);

        public static bool IsLoggedIn => IsActiveUser;

        public static bool IsAdmin =>
            IsActiveUser &&
            (CurrentUser!.RoleId == 2 ||
             string.Equals(CurrentUser.Role?.RoleName, "Admin", StringComparison.OrdinalIgnoreCase));

        public static string DisplayName =>
            CurrentUser != null ? CurrentUser.FullName : "Khách vãng lai";

        public static string RoleDisplay =>
            CurrentUser == null ? "Khách (Guest)" : (IsAdmin ? "Quản trị viên (Admin)" : "Khách hàng (Customer)");

        public static bool RequireLogin(Window? owner = null)
        {
            if (CurrentUser != null)
            {
                if (IsActiveUser) return true;
                Logout();
            }

            var loginWin = new LoginWindow { IsModalLogin = true };
            if (owner != null && owner.IsLoaded && owner.IsVisible)
            {
                loginWin.Owner = owner;
                loginWin.WindowStartupLocation = WindowStartupLocation.CenterOwner;
            }

            return loginWin.ShowDialog() == true && IsActiveUser;
        }

        public static int NormalizeRentalDays(int days) => days switch
        {
            14 => 14,
            30 => 30,
            _ => 7
        };

        public static void SetCartRentalDays(int userId, int bookId, int days)
        {
            _cartRentalDays[(userId, bookId)] = NormalizeRentalDays(days);
        }

        public static int GetCartRentalDays(int userId, int bookId, int defaultDays = 7)
        {
            return _cartRentalDays.TryGetValue((userId, bookId), out int days)
                ? NormalizeRentalDays(days)
                : NormalizeRentalDays(defaultDays);
        }

        public static void RemoveCartRentalDays(int userId, int bookId)
        {
            _cartRentalDays.Remove((userId, bookId));
        }

        public static void ClearCartRentalDays(int userId)
        {
            var keys = new List<(int UserId, int BookId)>();
            foreach (var key in _cartRentalDays.Keys)
            {
                if (key.UserId == userId) keys.Add(key);
            }
            foreach (var key in keys)
            {
                _cartRentalDays.Remove(key);
            }
        }

        public static void Logout()
        {
            if (CurrentUser != null)
            {
                ClearCartRentalDays(CurrentUser.UserId);
            }
            CurrentUser = null;
        }
    }
}


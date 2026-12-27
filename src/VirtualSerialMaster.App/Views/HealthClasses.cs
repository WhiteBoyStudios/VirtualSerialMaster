// SPDX-License-Identifier: Artistic-2.0
using Avalonia.Data.Converters;
using VirtualSerialMaster.App.ViewModels;

namespace VirtualSerialMaster.App.Views;

public static class HealthIs
{
    public static FuncValueConverter<Health, bool> Good { get; } = new(h => h == Health.Good);
    public static FuncValueConverter<Health, bool> Waiting { get; } = new(h => h == Health.Waiting);
}

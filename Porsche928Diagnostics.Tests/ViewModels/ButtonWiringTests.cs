using System.IO;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using FluentAssertions;
using Porsche928Diagnostics.ViewModels;

namespace Porsche928Diagnostics.Tests.ViewModels;

/// <summary>
/// WPF ignores a button whose command name doesn't exist — it just does
/// nothing when clicked. These tests turn that silence into a failure.
/// Note: [RelayCommand] on ConnectAsync generates "ConnectCommand", without
/// the "Async".
/// </summary>
public class ButtonWiringTests
{
    [Theory]
    [InlineData("MainWindow.xaml", typeof(MainViewModel))]
    [InlineData("Views/LhView.xaml", typeof(LhViewModel))]
    [InlineData("Views/EzkView.xaml", typeof(EzkViewModel))]
    [InlineData("Views/PsdView.xaml", typeof(PsdViewModel))]
    [InlineData("Views/RdkView.xaml", typeof(RdkViewModel))]
    [InlineData("Views/AirbagView.xaml", typeof(AirbagViewModel))]
    [InlineData("Views/AlarmView.xaml", typeof(AlarmViewModel))]
    [InlineData("Views/DiscoveryView.xaml", typeof(DiscoveryViewModel))]
    public void EveryButton_IsBoundToACommandThatExists(string xamlFile, Type viewModel)
    {
        var commands = XDocument.Load(Path.Combine(AppFolder(), xamlFile))
            .Descendants()
            .Select(element => element.Attribute("Command")?.Value)
            .OfType<string>()
            .Select(binding => Regex.Match(binding, @"^\{Binding (\w+)\}$").Groups[1].Value)
            .ToList();

        commands.Should().NotBeEmpty();
        commands.Where(name => viewModel.GetProperty(name) is null).Should().BeEmpty();
    }

    [Fact]
    public void ConnectAndDisconnect_FollowTheConnectionState()
    {
        var vm = new MainViewModel { SelectedPort = null };
        int connectRefreshes = 0, disconnectRefreshes = 0;
        vm.ConnectCommand.CanExecuteChanged += (_, _) => connectRefreshes++;
        vm.DisconnectCommand.CanExecuteChanged += (_, _) => disconnectRefreshes++;

        vm.ConnectCommand.CanExecute(null).Should().BeFalse("no port is selected");

        vm.SelectedPort = "COM_TEST";
        connectRefreshes.Should().Be(1, "the button must be told a port is now selected");
        vm.ConnectCommand.CanExecute(null).Should().BeTrue();

        vm.IsConnected = true;
        connectRefreshes.Should().Be(2);
        disconnectRefreshes.Should().Be(1, "otherwise Disconnect stays greyed out");
        vm.ConnectCommand.CanExecute(null).Should().BeFalse();
        vm.DisconnectCommand.CanExecute(null).Should().BeTrue();
    }

    private static string AppFolder([CallerFilePath] string thisFile = "")
        => Path.Combine(Path.GetDirectoryName(thisFile)!, "..", "..", "Porsche928Diagnostics");
}

using System.Text.Json.Nodes;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Unity.Core;

namespace Unity.Windows;

internal sealed partial class PhoneWindow
{
    private void RenderCalls()
    {
        var state = State["phone_state"] as JsonObject ?? new(); var signature = state.ToJsonString();
        if (callsSignature == signature) return; callsSignature = signature;
        StopTone(); calls.Children.Clear(); popupCalls?.Children.Clear();
        RenderCallPanel(calls, state, false); if (popupCalls != null) RenderCallPanel(popupCalls, state, true);
        popupEnd?.Children.Clear();
        if (popupEnd != null) foreach (var call in Items(state["calls"]).Where(c => c.Bool("canEnd") && c["parentId"] == null))
            popupEnd.Children.Add(Command("End " + call.Str("name", call.Str("number", "call")), "endCall", Wire.Object(("callId", call.Str("id")))));
    }
    private void RenderCallPanel(StackPanel target, JsonObject state, bool full)
    {
        var active = Items(state["calls"]).Where(c => c.Num("state") != 7).ToArray();
        if (active.Length == 0) { if (full) target.Children.Add(Ui.Text("No active call", 24, true)); return; }
        if (!full) { target.Children.Add(Button("Open call controls", () => { ShowCallWindow(); return Task.CompletedTask; })); }
        foreach (var call in active)
        {
            var id = call.Str("id"); var args = Wire.Object(("callId", id));
            var panel = Ui.Stack(12); panel.Children.Add(Ui.Text(call.Str("name", call.Str("number", "Private caller")), full ? 28 : 20, true));
            panel.Children.Add(Ui.Text(call.Str("status") + " · " + call.Str("simLabel"), 13, dim: true));
            if (call.Num("connectedAt") > 0) { var label = Ui.Text("", 20); label.Tag = call.Num("connectedAt"); panel.Children.Add(label); }
            if (!full) { target.Children.Add(Ui.Card(panel, 16)); continue; }
            var photo = new Image { Width = 80, Height = 80 }; panel.Children.Add(photo);
            Run(async () => { var result = await Rpc("getCallPhoto", args); await SetPhoto(photo, result.Str("photo")); });
            var controls = Ui.Stack(8);
            if (call.Bool("canAnswer")) { controls.Children.Add(Command("Answer", "answerCall", args)); controls.Children.Add(Command("Decline", "rejectCall", args)); }
            controls.Children.Add(Command("End call", "endCall", args, call.Bool("canEnd")));
            controls.Children.Add(Command(call.Bool("canResume") ? "Resume" : "Hold", call.Bool("canResume") ? "resumeCall" : "holdCall", args, call.Bool("canResume") || call.Bool("canHold")));
            controls.Children.Add(Command("Swap calls", "swapCalls", args, call.Bool("canSwap") || (call.Bool("canHold") && active.Any(c => c.Bool("canResume")))));
            controls.Children.Add(Command("Merge calls", "mergeCall", args, call.Bool("canMerge")));
            if (call["parentId"] != null) controls.Children.Add(Command("Separate participant", "splitCall", args, call.Bool("canSplit")));
            controls.Children.Add(Command(state.Bool("muted") ? "Unmute" : "Mute", "setMuted", Wire.Object(("enabled", !state.Bool("muted")))));
            var choices = (call["accountChoices"] as JsonArray ?? new()).Select(x => x?.GetValue<string>() ?? "").ToArray();
            foreach (var account in Items(sims).Where(s => choices.Contains(s.Str("id")))) controls.Children.Add(Command("Use " + account.Str("label"), "selectCallAccount", Wire.Object(("callId", id), ("simId", account.Str("id")))));
            if (state["postDialWait"] is JsonObject wait && wait.Str("callId") == id)
            {
                controls.Children.Add(Ui.Text("Continue with " + wait.Str("digits") + "?"));
                controls.Children.Add(Command("Continue", "continuePostDial", Wire.Object(("callId", id), ("proceed", true))));
                controls.Children.Add(Command("Cancel remaining digits", "continuePostDial", Wire.Object(("callId", id), ("proceed", false))));
            }
            panel.Children.Add(controls);
            var tones = new Grid { RowSpacing = 8, ColumnSpacing = 8 };
            for (int i = 0; i < 3; i++) tones.ColumnDefinitions.Add(new() { Width = new(1, GridUnitType.Star) });
            for (int i = 0; i < 4; i++) tones.RowDefinitions.Add(new() { Height = GridLength.Auto });
            for (int i = 0; i < 12; i++)
            {
                var digit = "123456789*0#"[i].ToString(); var b = new Button { Content = digit, MinHeight = 48, HorizontalAlignment = HorizontalAlignment.Stretch }; AutomationProperties.SetName(b, "Tone " + digit);
                b.PointerPressed += (_, e) => { b.CapturePointer(e.Pointer); StartTone(id, digit); e.Handled = true; };
                b.PointerReleased += (_, _) => { StopTone(); b.ReleasePointerCaptures(); };
                b.PointerCanceled += (_, _) => StopTone(); b.PointerCaptureLost += (_, _) => StopTone();
                b.KeyDown += (_, e) => { if (e.Key is global::Windows.System.VirtualKey.Space or global::Windows.System.VirtualKey.Enter) { StartTone(id, digit); e.Handled = true; } };
                b.KeyUp += (_, _) => StopTone(); b.LostFocus += (_, _) => StopTone(); Grid.SetRow(b, i / 3); Grid.SetColumn(b, i % 3); tones.Children.Add(b);
            }
            panel.Children.Add(tones); target.Children.Add(Ui.Card(panel, 20));
        }
        if (full)
        {
            target.Children.Add(Ui.Text("Audio output", 18, true));
            foreach (var endpoint in Items(state["endpoints"]))
                target.Children.Add(Command((endpoint.Str("id") == state.Str("currentEndpointId") ? "✓ " : "") + endpoint.Str("name"), "setAudioEndpoint", Wire.Object(("endpointId", endpoint.Str("id")))));
            var add = Ui.Entry("Add a call"); target.Children.Add(add);
            var button = Button("Call another number", () => Dial(add.Text)); button.IsEnabled = state.Bool("canAddCall"); target.Children.Add(button);
            if (state.Str("error").Length > 0) target.Children.Add(Ui.Text(state.Str("error")));
            target.Children.Add(Ui.Text("Call audio uses the outputs Android reports above. Windows Bluetooth music reception does not provide a hands-free call microphone.", 12, dim: true));
        }
        UpdateTimers();
    }
    private void StartTone(string id, string digit)
    {
        if (toneCall != null) return; toneCall = id;
        Run(async () => { await Rpc("sendDtmf", Wire.Object(("callId", id), ("digit", digit))); });
    }
    private void StopTone()
    {
        var id = toneCall; toneCall = null;
        if (id != null && Device != null && Ready) Run(async () => { await Rpc("stopDtmf", Wire.Object(("callId", id))); });
    }
    private void UpdateTimers()
    {
        static void Update(DependencyObject node)
        {
            if (node is TextBlock { Tag: long started } text)
            {
                var elapsed = TimeSpan.FromMilliseconds(Math.Max(0, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() - started));
                text.Text = elapsed.TotalHours >= 1 ? elapsed.ToString(@"h\:mm\:ss") : elapsed.ToString(@"m\:ss");
            }
            for (var i = 0; i < Microsoft.UI.Xaml.Media.VisualTreeHelper.GetChildrenCount(node); i++) Update(Microsoft.UI.Xaml.Media.VisualTreeHelper.GetChild(node, i));
        }
        Update(calls); if (popupCalls != null) Update(popupCalls);
    }
}

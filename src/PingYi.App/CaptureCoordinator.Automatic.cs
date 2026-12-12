using PingYi.Core;

namespace PingYi.App;

public sealed partial class CaptureCoordinator
{
    private async Task ProcessAutomaticAsync(OperationContext operation, ResultWindow window, ImageFrame image)
    {
        EnsureCurrent(operation);
        window.SetLoading(CaptureUiText.Preparing, CaptureUiText.LocalProbePrivacy);
        IReadOnlyList<QrCodeResult> codes;
        try
        {
            using var timing = CaptureTiming.Current?.Measure("qr_decode");
            codes = await WithTimeoutAsync(token => services.QrCodeDecoder.DecodeAsync(image, token),
                TimeSpan.FromSeconds(8), operation.Token, "auto_qr_timeout", "二维码探测超时。");
        }
        catch (OperationCanceledException) when (operation.Token.IsCancellationRequested) { throw; }
        catch (Exception)
        {
            // An inconclusive probe must not fall through to a remembered remote approval.
            EnsureCurrent(operation);
            window.SetAutomaticProbeFailure();
            return;
        }
        EnsureCurrent(operation);
        var decision = AutomaticCapture.Decide(codes.Count);
        window.SetAutomaticDecision(decision);
        if (decision.Reason == CaptureDecisionReason.DecodedQr)
        {
            window.SetQrResults(codes);
            return;
        }
        window.SetPurpose(decision.Purpose!.Value);
        await ProcessTextAsync(operation, window, image);
    }
}

using System.Security.Cryptography;
using HIB.Core.Phone;
using HIB.Core.Space;
using HIB.ViewModels;
using SkiaSharp;

namespace HIB.FakePhone;

/// <summary>"Take a picture" (docs/SPACE.md §19): the request, the phone's answers in plain words, and the picture that comes back.</summary>
public class CameraTests
{
    static byte[] Jpeg(int w, int h)
    {
        using var bmp = new SKBitmap(w, h);
        using (var c = new SKCanvas(bmp)) c.Clear(SKColors.Coral);
        using var img = SKImage.FromBitmap(bmp);
        return img.Encode(SKEncodedImageFormat.Jpeg, 80).ToArray();
    }

    static async Task SendPictureAsync(FakePhone phone, string name, byte[] content, string? inStart, string? inInit)
    {
        var id = Guid.NewGuid().ToString();
        await phone.SendAsync("flickStart", new { id, kind = "image", name, mime = "image/jpeg", size = content.Length, exitXRatio = 0.5, velocity = 1800.0, angle = 0.0, cameraId = inStart });
        await phone.SendAsync("fileTransferInit", new { id, name, size = content.Length, mime = "image/jpeg", chunkSize = content.Length, flickId = id, cameraId = inInit });
        await phone.SendAsync("fileChunk", new { id, index = 0, chunk = Convert.ToBase64String(content) });
        await phone.SendAsync("fileTransferComplete", new { id, name, size = content.Length });
    }

    static async Task<string> AskAsync(TestHost host, FakePhone phone)
    {
        Assert.True(await host.Core.Camera.TakePictureAsync());
        return (await phone.WaitForAsync("cameraRequest")).Data.GetProperty("id").GetString()!;
    }

    [Fact]
    public async Task The_request_names_this_computer_and_the_states_are_said_in_plain_words()
    {
        await using var host = new TestHost(name: "Office PC");
        await using var phone = await host.ConnectPhoneAsync();
        var camera = host.Core.Camera;
        var notices = new List<PhoneCameraNotice>();
        camera.Notice += n => { lock (notices) notices.Add(n); };

        Assert.True(await camera.TakePictureAsync());
        Assert.Equal(PhoneCamera.AskingText, camera.Status);
        var ask = (await phone.WaitForAsync("cameraRequest")).Data;
        Assert.Equal(["from", "id"], ask.EnumerateObject().Select(p => p.Name).Order());
        Assert.Equal("Office PC", ask.GetProperty("from").GetString());
        var id = ask.GetProperty("id").GetString()!;
        Assert.True(Guid.TryParse(id, out _));

        await phone.SendAsync("cameraState", new { id, state = "tap", count = 0 });
        Assert.True(await Eventually.TrueAsync(() => camera.State == PhoneCameraState.Tap));
        Assert.Equal(PhoneCamera.TapText, camera.Status);
        Assert.True(await Eventually.TrueAsync(() => { lock (notices) return notices.Count == 1; }));

        await phone.SendAsync("cameraState", new { id = "someone else's", state = "closed" }); // not ours: ignored
        await phone.SendAsync("cameraState", new { id, state = "opened", count = 0 });
        Assert.True(await Eventually.TrueAsync(() => camera.State == PhoneCameraState.Open));
        Assert.Equal("Your phone's camera is open", camera.Status);
        await phone.SendAsync("cameraState", new { id, state = "sent", count = 1 });
        Assert.True(await Eventually.TrueAsync(() => camera.Status == "Your phone's camera is open · 1 picture"));
        await phone.SendAsync("cameraState", new { id, state = "sent", count = 2 });
        Assert.True(await Eventually.TrueAsync(() => camera.Status == "Your phone's camera is open · 2 pictures"));
        await phone.SendAsync("cameraState", new { id, state = "closed", count = 2 });
        Assert.True(await Eventually.TrueAsync(() => !camera.IsWaiting));
        Assert.Null(camera.Status);
    }

    [Theory]
    [InlineData("noCamera", "No camera")]
    [InlineData("noPermission", "Your phone's camera isn't allowed yet")]
    [InlineData("busy", "Your phone's camera is busy")]
    [InlineData("something new", "Your phone's camera didn't open")]
    public async Task A_failure_is_said_once_and_ends_the_wait(string error, string title)
    {
        await using var host = new TestHost();
        await using var phone = await host.ConnectPhoneAsync();
        PhoneCameraNotice? notice = null;
        host.Core.Camera.Notice += n => notice = n;
        var id = await AskAsync(host, phone);
        await phone.SendAsync("cameraState", new { id, state = "failed", error });
        Assert.True(await Eventually.TrueAsync(() => notice is not null));
        Assert.Equal(title, notice!.Title);
        Assert.False(host.Core.Camera.IsWaiting);
    }

    [Fact]
    public async Task A_picture_that_couldnt_be_sent_leaves_the_camera_open()
    {
        await using var host = new TestHost();
        await using var phone = await host.ConnectPhoneAsync();
        PhoneCameraNotice? notice = null;
        host.Core.Camera.Notice += n => notice = n;
        var id = await AskAsync(host, phone);
        await phone.SendAsync("cameraState", new { id, state = "opened" });
        await phone.SendAsync("cameraState", new { id, state = "failed", error = "sendFailed" });
        Assert.True(await Eventually.TrueAsync(() => notice is not null));
        Assert.Contains("gallery", notice!.Body);
        Assert.Equal(PhoneCameraState.Open, host.Core.Camera.State);
    }

    [Fact]
    public async Task Cancel_tells_the_phone_and_a_new_request_replaces_the_old_one()
    {
        await using var host = new TestHost();
        await using var phone = await host.ConnectPhoneAsync();
        var first = await AskAsync(host, phone);
        var second = await AskAsync(host, phone);
        Assert.NotEqual(first, second);
        await phone.SendAsync("cameraState", new { id = second, state = "opened" });
        Assert.True(await Eventually.TrueAsync(() => host.Core.Camera.State == PhoneCameraState.Open));
        await phone.SendAsync("cameraState", new { id = first, state = "closed" });
        await Task.Delay(200, TestContext.Current.CancellationToken);
        Assert.Equal(PhoneCameraState.Open, host.Core.Camera.State);
        await host.Core.Camera.CancelAsync();
        Assert.Equal(second, (await phone.WaitForAsync("cameraCancel")).Data.GetProperty("id").GetString());
        Assert.False(host.Core.Camera.IsWaiting);
    }

    [Theory]
    [InlineData(true, true)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public async Task Our_picture_lands_like_any_flick_and_goes_on_the_clipboard(bool inStart, bool inInit)
    {
        await using var host = new TestHost();
        await using var phone = await host.ConnectPhoneAsync();
        ReceivedFile? received = null;
        host.Core.Files.Received += f => received = f;
        var id = await AskAsync(host, phone);
        var jpeg = Jpeg(4000, 3000);
        await SendPictureAsync(phone, "IMG_1.jpg", jpeg, inStart ? id : null, inInit ? id : null);
        await phone.WaitForAsync("flickLanded");
        Assert.True(await Eventually.TrueAsync(() => host.Clipboard.Image is not null, TimeSpan.FromSeconds(10)));
        using var onClipboard = SKBitmap.Decode(host.Clipboard.Image);
        Assert.Equal((3072, 2304), (onClipboard.Width, onClipboard.Height));
        Assert.Equal(jpeg, await File.ReadAllBytesAsync(received!.Path, TestContext.Current.CancellationToken)); // the file keeps its full size
        Assert.False(await phone.ReceivesWithinAsync("clipboardImageUpdate", TimeSpan.FromMilliseconds(700))); // it isn't sent back
    }

    [Fact]
    public async Task A_picture_may_arrive_after_the_camera_closed()
    {
        await using var host = new TestHost();
        await using var phone = await host.ConnectPhoneAsync();
        var id = await AskAsync(host, phone);
        await phone.SendAsync("cameraState", new { id, state = "closed", count = 1 });
        await SendPictureAsync(phone, "late.jpg", Jpeg(60, 40), id, id);
        Assert.True(await Eventually.TrueAsync(() => host.Clipboard.Image is not null));
    }

    [Fact]
    public async Task Someone_elses_picture_is_an_ordinary_flick()
    {
        await using var host = new TestHost();
        await using var phone = await host.ConnectPhoneAsync();
        ReceivedFile? received = null;
        host.Core.Files.Received += f => received = f;
        await AskAsync(host, phone);
        var other = Guid.NewGuid().ToString();
        await SendPictureAsync(phone, "other.jpg", Jpeg(60, 40), other, other);
        Assert.True(await Eventually.TrueAsync(() => received is not null));
        await Task.Delay(400, TestContext.Current.CancellationToken);
        Assert.Null(host.Clipboard.Image);
    }

    [Fact]
    public async Task A_silent_phone_is_told_about_and_a_lost_link_ends_the_wait()
    {
        await using var host = new TestHost();
        var phone = await host.ConnectPhoneAsync();
        PhoneCameraNotice? notice = null;
        host.Core.Camera.Notice += n => notice = n;
        host.Core.Camera.AnswerTimeout = TimeSpan.FromMilliseconds(200);
        await AskAsync(host, phone);
        Assert.True(await Eventually.TrueAsync(() => notice is not null));
        Assert.Equal("Your phone didn't answer", notice!.Title);
        Assert.False(host.Core.Camera.IsWaiting);

        host.Core.Camera.AnswerTimeout = TimeSpan.FromSeconds(30);
        await AskAsync(host, phone);
        await phone.DisposeAsync();
        Assert.True(await Eventually.TrueAsync(() => !host.Core.Camera.IsWaiting && !host.Core.Camera.CanTake, TimeSpan.FromSeconds(10)));
        Assert.Equal("No phone linked", host.Core.Camera.Unavailable);
        Assert.False(await host.Core.Camera.TakePictureAsync());
    }

    [Fact]
    public async Task The_menu_says_what_it_does_or_why_it_cant()
    {
        await using var host = new TestHost();
        Assert.Equal("Take a picture (no phone linked)", CameraActions.TrayText(host.Core.Camera));
        Assert.Equal([("Send a file (no phone linked)", (SpaceDevice?)null)], CameraActions.SendEntries([]));
        await using var phone = await host.ConnectPhoneAsync();
        Assert.Equal("Take a picture", CameraActions.TrayText(host.Core.Camera));
        var id = await AskAsync(host, phone);
        await phone.SendAsync("cameraState", new { id, state = "opened" });
        Assert.True(await Eventually.TrueAsync(() => CameraActions.TrayText(host.Core.Camera) == "Your phone's camera is open (close it)"));
        Assert.True(await Eventually.TrueAsync(() => CameraActions.SendEntries(host.Core.Space.Devices) is [{ Header: "Send a file…", Device.IsPhone: true }]));
    }
}

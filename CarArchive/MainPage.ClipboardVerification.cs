using System.Text.Json;
using CarArchive.Core;
using Microsoft.UI.Xaml;
using Windows.ApplicationModel.DataTransfer;
using Windows.Storage;
namespace CarArchive;
public sealed partial class MainPage
{
    private Action<DataPackage> clipboardWriter=Clipboard.SetContent;
    private async Task WarmClipboardAsync() {try {await VM.Images.WarmClipboardEncoderAsync();await Task.Run(()=>{var package=new DataPackage();package.RequestedOperation=DataPackageOperation.Copy;_ = Clipboard.IsHistoryEnabled();});}catch{}}

    private long clipboardRevision;

    private async Task CopyVerificationAsync()
    {
        CapturePreviewVideoPosition();
        var group = RequireGroup();
        var photos = group.Photos.Where(p => !p.Excluded && p.Crop is not null).Select(p => p.Snapshot()).ToList();
        if (photos.Count == 0) photos = UploadSelection.Select(group).Select(p => p.Snapshot()).ToList();
        if (photos.Count == 0) throw new InvalidOperationException("没有可复制的图片。");

        var revision = ++clipboardRevision;
        var directory = Path.Combine(ViewModels.MainViewModel.DataDirectory, "clipboard", group.Id);
        var images = VM.Images;
        // Publish ownership before the first await. Consumers wait for this snapshot, never the last copy.
        var files = new Lazy<Task<IReadOnlyList<IStorageItem>>>(() => Task.Run(async () =>
        {
            Directory.CreateDirectory(directory);
            var result = new List<IStorageItem>();
            foreach (var photo in photos)
            {
                var path = Path.Combine(directory, Guid.NewGuid().ToString("N") + ".jpg");
                await File.WriteAllBytesAsync(path, await images.ClipboardJpegAsync(photo, default));
                result.Add(await StorageFile.GetFileFromPathAsync(path));
            }
            return (IReadOnlyList<IStorageItem>)result.AsReadOnly();
        }));
        var package = new DataPackage { RequestedOperation = DataPackageOperation.Copy };
        package.SetText(BuildVerificationPrompt(group.Confirmed));
        package.SetDataProvider(StandardDataFormats.StorageItems, request => SupplyClipboard(request, files.Value, false));
        if (photos.Count == 1)
            package.SetDataProvider(StandardDataFormats.Bitmap, request => SupplyClipboard(request, files.Value, true));
        clipboardWriter(package);
        CrashJournal.Trace("Clipboard.Published", group.Id, photos.Count);
        VM.Status = "已提交剪贴板，可立即粘贴。";
        try
        {
            await files.Value;
            CrashJournal.Trace("Clipboard.Ready", group.Id, photos.Count);
            if (revision == clipboardRevision && displayed == group)
                VM.Status = $"已复制 {photos.Count} 张验证图片及提示词。未调用 API。";
        }
        catch (Exception error)
        {
            CrashJournal.Fault("Clipboard.Encode", error, group.Id);
            if (revision == clipboardRevision) VM.Status = "图片复制失败，请检查原图后重试。";
        }
    }

    private static async void SupplyClipboard(DataProviderRequest request, Task<IReadOnlyList<IStorageItem>> files, bool bitmap)
    {
        DataProviderDeferral? deferral = null;
        try
        {
            deferral = request.GetDeferral();
            var items = await files.ConfigureAwait(false);
            if (bitmap) request.SetData(Windows.Storage.Streams.RandomAccessStreamReference.CreateFromFile((StorageFile)items[0]));
            else request.SetData(items);
        }
        catch (Exception error) { CrashJournal.Fault("Clipboard.Provider", error); }
        finally
        {
            try { deferral?.Complete(); }
            catch (Exception error) { CrashJournal.Fault("Clipboard.Deferral", error); }
        }
    }

    private static string BuildVerificationPrompt(CarIdentity identity)=>$"""
            请独立重新识别图片中的同一目标车辆，并同时核验候选。待验证候选：{JsonSerializer.Serialize(identity,StateStore.Json)}
            回复第一行必须直接写结论：完全通过、部分通过、通过但有补充、不通过、证据不足，五选一。候选全部正确且没有实质补充时用「完全通过」；能确认的同时仍有部分不符或不确定时用「部分通过」；候选正确且有新的已核实细节时用「通过但有补充」。
            查阅制造商资料，对照车系、具体型号（含高阶版本或特别版）、代次、底盘代号、改款和车身的可见辨识特征。核对同市场及相近车型年款，尤其核查官方外观套件是否能让其他版本呈现相同外观。逐项列出符合、矛盾或不可见，并附真实来源。
            仅当当前视角全部可见特征吻合且有排他证据唯一确定时，才可认定具体动力、配置、特别版或限量版。逐字核对可读尾标及外观，模糊字符不可猜测。无矛盾本身不能作为唯一证据。不能排除其他版本时只填可证实的基础车型，删除候选中未经证实的细节和限量数字。宝马保留可确认的 xDrive 等驱动标识。
            可见特征与目标有明确冲突时，判定「不通过」。照片缺少有区分力的角度、关键细节不可辨，或其他版本确有外观完全相同的官方套件而无法从图中区分时，判定「证据不足」，可分别报告车系和具体版本的结果。
            若为特别版或高阶版本，还须报告厂商公布的限量台数，并说明全球、地区或分批口径及来源。确认非限量时说明非限量；找不到可信台数时说明未公布或无法核实，不猜测。
            Package 仅填有证据确认实车加装的原厂选装包或第三方套件，核对具体市场、年款和版本；该型号或特别版标配的套件、配置等级及版本名称均不重复填入，无法确定为选配或无法确认已安装时留空。
            无论上述结论为何，本次回复最后都必须交付一个独立、可直接粘贴的完整 JSON 对象，重建实际拍到的车辆记录。不要输出空对象、只列修改项、仅复核候选、请求确认或询问是否需要完整字段。结合图片及可靠资料，填入所有可核实的具体信息，包括原候选遗漏的细节；错误字段直接改正。所有字段都要出现且值为字符串：Brand、Series、Variant、Body、OfficialName、Generation、Code、Phase、Package、ProductionYears、WorldwideLimit。仅确实未知的单个字段留空。Variant 写从车系开始的完整英文营销型号；无法区分配置时仍填写能确认的完整车系。ProductionYears 填所识别改款阶段的起止年份（含改款前阶段），格式 YYYY-YYYY，仍在生产时使用 YYYY-，仅一年的车型可用 YYYY。WorldwideLimit 只填厂商可核实的全球限量总台数，写数字字符串，例如 "125"。地区配额、分批数量、非限量或无法核实时留空。
            """+"\n"+IdentityFieldContract.IdentificationInstructions;

    private void CopyVerificationPrompt_Click(object sender,RoutedEventArgs e)
    {
        if(VM.Selected is not { } group){VM.Status="请先选择分组。";return;}
        ++clipboardRevision;
        var package=new DataPackage();package.SetText(BuildVerificationPrompt(group.Confirmed));clipboardWriter(package);
        VM.Status="验证提示词已复制。";
    }
}

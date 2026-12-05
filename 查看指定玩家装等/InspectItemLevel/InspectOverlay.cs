using Dalamud.Bindings.ImGui;
using Dalamud.Interface.GameFonts;
using Dalamud.Interface.ManagedFontAtlas;
using Dalamud.Interface.Textures;
using Dalamud.Interface.Textures.TextureWraps;
using Dalamud.Plugin;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Game.UI;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using FFXIVClientStructs.FFXIV.Component.GUI;
using System.Numerics;

namespace InspectItemLevel;

/// <summary>
/// 在“检视”（CharacterInspect）窗口上叠加显示目标玩家的平均品级。
/// 外观复刻“角色”界面装备栏顶部的品级标识：五瓣花图标 + 青色四位数字。
/// 数值直接读游戏自己算好的 <see cref="Inspect.AverageItemLevel"/>，与“角色”界面显示的数字一致。
/// </summary>
public sealed unsafe class InspectOverlay
{
    private const string InspectAddonName = "CharacterInspect";

    /// <summary>性格图标在 ui/uld/Character.tex 里的位置（“角色”界面品级标识用的就是这块）。</summary>
    private const float IconU = 176f;
    private const float IconV = 136f;
    private const float IconPartSize = 24f;

    /// <summary>该贴图的原始尺寸，用来算 UV。</summary>
    private const float TextureWidth = 256f;
    private const float TextureHeight = 220f;

    /// <summary>图标占用的窗口单位（游戏里就是 24×24 的节点）。</summary>
    private const float IconSize = 24f;

    /// <summary>#45B2AE：从游戏“角色”界面品级数字上直接取样得到的青色（比截图里看着更暗淡）。</summary>
    private const uint ItemLevelColor = 0xFFAEB245u;

    private readonly IGameGui gameGui;
    private readonly IPluginLog log;
    private readonly PluginConfiguration configuration;
    private readonly IDalamudPluginInterface pluginInterface;
    private readonly ISharedImmediateTexture? iconTexture;

    private IFontHandle? itemLevelFont;

    private bool loggedGeometry;

    public InspectOverlay(
        IGameGui gameGui,
        IPluginLog log,
        PluginConfiguration configuration,
        IDalamudPluginInterface pluginInterface,
        ITextureProvider textureProvider)
    {
        this.gameGui = gameGui;
        this.log = log;
        this.configuration = configuration;
        this.pluginInterface = pluginInterface;

        try
        {
            // 用卫月的共享贴图缓存，避免每次插件重载都自己创建/销毁一张 GPU 贴图。
            this.iconTexture = textureProvider.GetFromGame("ui/uld/Character.tex");
        }
        catch (Exception exception)
        {
            this.log.Error(exception, "[InspectItemLevel] 取品级图标贴图失败。");
        }

        // 游戏字体等到真正需要显示时再要，避免每次插件重载都动一次字体图集。
    }

    /// <summary>释放字体句柄（共享贴图由卫月自己管理，不需要我们释放）。</summary>
    public void Dispose()
    {
        try
        {
            this.itemLevelFont?.Dispose();
        }
        catch (Exception exception)
        {
            this.log.Error(exception, "[InspectItemLevel] 释放品级字体失败。");
        }
    }

    /// <summary>取当前可见且已就绪的检视窗口。</summary>
    public AtkUnitBase* GetInspectAddon()
    {
        var addon = this.gameGui.GetAddonByName<AtkUnitBase>(InspectAddonName, 1);
        if (addon == null || !addon->IsVisible || !addon->IsReady)
        {
            return null;
        }

        return addon;
    }

    /// <summary>读取正在被检视的玩家的平均品级；读不到返回 0。</summary>
    public ushort GetInspectedItemLevel(out uint entityId, out string name)
    {
        entityId = 0;
        name = string.Empty;

        var state = UIState.Instance();
        if (state == null)
        {
            return 0;
        }

        var inspect = state->Inspect;
        entityId = inspect.EntityId;
        name = inspect.NameString;
        return inspect.AverageItemLevel;
    }

    /// <summary>UI 绘制回调：在检视窗口上画品级标识。</summary>
    public void Draw()
    {
        try
        {
            if (!this.configuration.Enabled || this.gameGui.GameUiHidden)
            {
                return;
            }

            var addon = this.GetInspectAddon();
            if (addon == null)
            {
                return;
            }

            var scale = addon->Scale <= 0f ? 1f : addon->Scale;

            if (!this.loggedGeometry)
            {
                this.loggedGeometry = true;
                this.log.Info(
                    $"[InspectItemLevel] 检视窗口就绪：Scale={scale:F3} " +
                    $"图标={(this.iconTexture == null ? "无" : "有")} 字体={(this.itemLevelFont?.Available == true ? "有" : "无")}");
            }

            if (this.configuration.DebugBox)
            {
                var drawList = ImGui.GetForegroundDrawList();
                var min = new Vector2(addon->X, addon->Y);
                var max = min + new Vector2(350f * scale, 550f * scale);
                drawList.AddRect(min, max, 0xFFFFFF00u, 0f, ImDrawFlags.None, 1.5f);
            }

            var itemLevel = this.GetInspectedItemLevel(out _, out _);
            if (itemLevel == 0)
            {
                return;
            }

            this.EnsureFont();

            // 和“角色”界面一致：固定四位，不足补零（17 → 0017）。
            var text = itemLevel.ToString("D4");

            var position = new Vector2(
                addon->X + (this.configuration.OffsetX * scale),
                addon->Y + (this.configuration.OffsetY * scale));

            var foreground = ImGui.GetForegroundDrawList();
            var iconSize = IconSize * scale;

            var hasIcon = false;
            if (this.configuration.ShowIcon && iconSize >= 4f &&
                this.iconTexture != null && this.iconTexture.TryGetWrap(out var wrap, out _))
            {
                hasIcon = true;
                var uv0 = new Vector2(IconU / TextureWidth, IconV / TextureHeight);
                var uv1 = new Vector2((IconU + IconPartSize) / TextureWidth, (IconV + IconPartSize) / TextureHeight);
                foreground.AddImage(
                    wrap.Handle,
                    position,
                    position + new Vector2(iconSize, iconSize),
                    uv0,
                    uv1,
                    0xFFFFFFFFu);
            }

            var textLeft = position.X + (hasIcon ? iconSize : 0f);
            this.DrawItemLevelText(foreground, text, textLeft, position.Y, hasIcon ? iconSize : 0f, scale);
        }
        catch (Exception exception)
        {
            this.log.Error(exception, "[InspectItemLevel] 绘制装等失败。");
        }
    }

    /// <summary>第一次真正要显示时才申请游戏字体句柄。</summary>
    private void EnsureFont()
    {
        if (this.itemLevelFont != null)
        {
            return;
        }

        try
        {
            this.itemLevelFont = this.pluginInterface.UiBuilder.FontAtlas.NewGameFontHandle(
                new GameFontStyle(GameFontFamilyAndSize.Meidinger20));
        }
        catch (Exception exception)
        {
            this.log.Error(exception, "[InspectItemLevel] 创建游戏字体失败。");
        }
    }

    private void DrawItemLevelText(
        ImDrawListPtr drawList,
        string text,
        float left,
        float top,
        float iconSize,
        float scale)
    {
        var font = ImGui.GetFont();
        var pushed = false;

        try
        {
            if (this.itemLevelFont is { Available: true })
            {
                this.itemLevelFont.Push();
                pushed = true;
                font = ImGui.GetFont();
            }

            var fontSize = this.configuration.FontSize * scale;
            if (fontSize < 6f)
            {
                return;
            }

            var textSize = ImGui.CalcTextSizeA(font, fontSize, float.MaxValue, 0f, text, out _);

            // 数字紧贴图标（图标贴图本身四周有透明留白，所以再往左收一点），并与图标竖直居中。
            var position = new Vector2(
                left + (-2.3f * scale),
                top + Math.Max(0f, (iconSize - textSize.Y) * 0.5f));

            drawList.AddText(font, fontSize, position, ItemLevelColor, text, 0f);
        }
        finally
        {
            if (pushed)
            {
                this.itemLevelFont!.Pop();
            }
        }
    }

    /// <summary>/命令 dump：把检视窗口、游戏读到的装等和节点树写进卫月日志，便于定位问题。</summary>
    public void Dump()
    {
        try
        {
            var addon = this.gameGui.GetAddonByName<AtkUnitBase>(InspectAddonName, 1);
            if (addon == null)
            {
                this.log.Info("[InspectItemLevel][dump] 检视窗口不存在（请先打开某个玩家的检视界面）。");
                return;
            }

            this.log.Info(
                $"[InspectItemLevel][dump] addon X={addon->X} Y={addon->Y} Scale={addon->Scale:F3} " +
                $"Visible={addon->IsVisible} Ready={addon->IsReady} Id={addon->Id}");

            var itemLevel = this.GetInspectedItemLevel(out var entityId, out var name);
            var state = UIState.Instance();
            if (state != null)
            {
                var inspect = state->Inspect;
                this.log.Info(
                    $"[InspectItemLevel][dump] Inspect EntityId={entityId:X8} Name={name} " +
                    $"Job={inspect.ClassJobId} Level={inspect.Level} AvgItemLevel={itemLevel}");
            }

            var agent = AgentInspect.Instance();
            if (agent != null)
            {
                var items = agent->Items;
                for (var i = 0; i < items.Length; i++)
                {
                    this.log.Info(
                        $"[InspectItemLevel][dump] item[{i}] ItemId={items[i].ItemId} " +
                        $"GlamourItemId={items[i].GlamourItemId} IconId={items[i].IconId}");
                }
            }

            var manager = &addon->UldManager;
            this.log.Info($"[InspectItemLevel][dump] 节点数={manager->NodeListCount}");
            for (var i = 0; i < manager->NodeListCount; i++)
            {
                var node = manager->NodeList[i];
                if (node == null)
                {
                    continue;
                }

                var absolute = GetAbsolutePosition(node);
                var line =
                    $"node[{i}] id={node->NodeId} type={node->Type} x={node->GetXFloat():F1} y={node->GetYFloat():F1} " +
                    $"abs=({absolute.X:F1},{absolute.Y:F1}) w={node->GetWidth()} h={node->GetHeight()} vis={node->IsVisible()}";

                if (node->Type == NodeType.Text)
                {
                    line += $" text=\"{node->GetAsAtkTextNode()->NodeText}\"";
                }

                this.log.Info("[InspectItemLevel][dump] " + line);
            }
        }
        catch (Exception exception)
        {
            this.log.Error(exception, "[InspectItemLevel] dump 失败。");
        }
    }

    /// <summary>沿父节点链累加 X/Y，得到相对窗口左上角的位置。</summary>
    private static Vector2 GetAbsolutePosition(AtkResNode* node)
    {
        var x = 0f;
        var y = 0f;
        var current = node;
        for (var depth = 0; current != null && depth < 32; depth++)
        {
            x += current->GetXFloat();
            y += current->GetYFloat();
            current = current->ParentNode;
        }

        return new Vector2(x, y);
    }
}

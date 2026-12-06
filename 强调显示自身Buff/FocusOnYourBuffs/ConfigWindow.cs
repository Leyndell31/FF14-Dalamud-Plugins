using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Windowing;
using System;
using System.Numerics;

namespace FocusOnYourBuffs
{
    public sealed class ConfigWindow : Window
    {
        private readonly Configuration _config;

        public ConfigWindow(Configuration config)
            : base("强调显示自身Buff###FocusOnYourBuffsConfig")
        {
            _config = config;

            Size = new Vector2(480f, 330f);
            SizeCondition = ImGuiCond.FirstUseEver;
        }

        public override void Draw()
        {
            bool enabled = _config.Enabled;
            if (ImGui.Checkbox("启用插件", ref enabled))
            {
                _config.Enabled = enabled;
                _config.Save();
            }

            ImGui.Spacing();

            float scale = _config.Scale;
            if (ImGui.SliderFloat("自身Buff图标放大倍数", ref scale, 1.0f, 2.0f, "%.2f", ImGuiSliderFlags.None))
            {
                _config.Scale = Math.Clamp(scale, 1.0f, 2.0f);
                _config.Save();
            }

            if (ImGui.Button("恢复默认 1.50", new Vector2(120f, 0f)))
            {
                _config.Scale = 1.5f;
                _config.Save();
            }

            ImGui.Spacing();

            bool ignoreVariant = _config.IgnoreVariantSkills;
            if (ImGui.Checkbox("忽略多变技能状态（不放大，排到自身Buff后面）", ref ignoreVariant))
            {
                _config.IgnoreVariantSkills = ignoreVariant;
                _config.Save();
            }

            ImGui.TextUnformatted("多变迷宫里「设置多变XX」只是技能携带标记，不是战斗增益；");
            ImGui.TextUnformatted("勾选后它们不会被放大，也不会挤在自身Buff前面。");

            ImGui.Spacing();

            bool sortByTime = _config.SortByRemainingTime;
            if (ImGui.Checkbox("自身Buff按剩余时间升序（快到期在前）", ref sortByTime))
            {
                _config.SortByRemainingTime = sortByTime;
                _config.Save();
            }

            ImGui.TextUnformatted("不勾选：保持游戏原生顺序（按状态表的显示优先度）。");
            ImGui.TextUnformatted("勾选后：出现新的自身Buff、或已有Buff续时（如战场风暴 30→60 秒）时重排一次，");
            ImGui.TextUnformatted("无倒计时的（如守护）排最后；倒计时自然递减不会触发重排，其余非自身Buff顺序不变。");

            ImGui.Spacing();
            ImGui.TextUnformatted("作用对象：状态效果 - 强化状态（HUD 上的自身 Buff 栏）");
            ImGui.TextUnformatted("自身赋予的 Buff 会排在最前面，其余 Buff 保持原有顺序。");
            ImGui.TextUnformatted("命令：/foyb dump 输出调试信息，/foyb reset 重置布局缓存。");
        }
    }
}

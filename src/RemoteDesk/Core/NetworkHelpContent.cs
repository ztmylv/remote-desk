namespace RemoteDesk;

internal sealed record NetworkHelpStep(
    string StepNumber,
    string Title,
    string Summary,
    string? CommandOrDetail = null);

internal sealed record NetworkHelpPromptScenario(
    string Key,
    string Title,
    string Subtitle,
    string Prompt);

internal static class NetworkHelpContent
{
    public const string FullAliyunGuideUrl = "https://github.com/zhengbaiyang/remote-desk/blob/main/docs/aliyun-server-guide.md";
    public const string RepoUrl = "https://github.com/zhengbaiyang/remote-desk";

    public const string DialogTitle = "自建组网帮助与 AI 一键部署";
    public const string DialogSubtitle = "同局域网 / NAT 打洞成功时走 P2P 加密直连（几乎零流量费）；无法打洞时自动经由你的私有节点高带宽中继。";

    public const string ExistingServerDeployTitle = "已有服务器 · 一键托管部署";
    public const string ExistingServerDeploySubtitle = "适合已经拥有 Linux 公网服务器的用户，直接粘贴给 Codex / Claude Code / OpenCode / Cursor 等 AI 终端 Agent 执行部署。";

    public const string ZeroToHeroAliyunTitle = "从零开始 · 阿里云 300 元券带教";
    public const string ZeroToHeroAliyunSubtitle = "适合零基础 / 高校学生用户，让 AI 从学生认证领券、服务器选型购买到一键部署与费用防坑全程手把手带教。";

    public static IReadOnlyList<NetworkHelpStep> TutorialSteps { get; } =
    [
        new(
            "1",
            "服务器选型（2C2G 足矣，重带宽轻配置）",
            "推荐 2 核 2G Linux（Ubuntu 22.04/24.04 LTS 或 Alibaba Cloud Linux 3）。首选轻量应用服务器高带宽套餐，或 ECS 经济型 e（包年包月 + 公网按使用流量计费、峰值拉到 50~100 Mbps）。切勿选择 1~3 Mbps 固定小水管带宽。",
            "提示：学生认证可领阿里云「云工开物」300 元无门槛券抵扣包年实例，另存 ¥20~¥50 现金余额用于按量流量扣费。"),
        new(
            "2",
            "安全组 / 防火墙放行必需端口",
            "在云厂商控制台入方向安全组（以及服务器内若启用的 ufw / firewalld）放行以下端口：",
            "11020/TCP（账号与设备同步） ｜ 11010/TCP + UDP（EasyTier P2P 引导与中继） ｜ 11011/TCP（WebSocket 备用通道）"),
        new(
            "3",
            "安装 Docker 并执行一键部署脚本",
            "SSH 登录服务器后安装 Docker（建议配置国内镜像加速），克隆仓库并运行一键脚本，按提示回车确认公网 IP 即可自动生成密钥、邀请码与自签名 TLS 证书：",
            "git clone https://github.com/zhengbaiyang/remote-desk.git && cd remote-desk && bash server/deploy.sh"),
        new(
            "4",
            "验证健康接口并接入 RemoteDesk 客户端",
            "在本机终端执行健康检查确认公网已打通；随后在 RemoteDesk「网络节点」填入同步服务器地址（https://<公网IP>:11020）与脚本输出的邀请码注册/登录，多台设备登录同一账号即可自动组网。",
            "curl -k https://<你的公网IP>:11020/api/v1/health"),
    ];

    public const string ExistingServerDeployPrompt =
"""
请你作为我的运维部署助手，帮我在一台已有的 Linux 公网服务器上部署 RemoteDesk 自建组网与账号同步节点（EasyTier + remotedesk-sync）。

请严格按以下流程执行，不要跳过检查，也不要泄露或提交任何真实密钥：
1. 先向我询问服务器公网 IP（或域名）、SSH 端口、登录用户名以及连接方式（密码 / SSH 密钥 / 已有 ~/.ssh/config 别名），确认可以连上服务器后再开始操作。
2. 登录后检查系统发行版（/etc/os-release）、架构与磁盘空间，并检查以下端口占用与系统防火墙（ufw / firewalld）状态：
   - 11020/TCP（账号同步 HTTPS 服务）
   - 11010/TCP 与 11010/UDP（EasyTier P2P 引导与中继主端口）
   - 11011/TCP（EasyTier WebSocket 备用通道）
   若启用了 ufw 或 firewalld，请确保先保留 SSH 端口（22/TCP 或自定义端口）再放行以上端口，并提醒我在云厂商控制台安全组/防火墙中同步放行。
3. 检查 Docker 与 Docker Compose 插件是否已安装；如未安装，请使用国内可用镜像源（例如阿里云镜像源）安装并启动 docker 服务；同时检查并配置国内 Docker 镜像加速源（/etc/docker/daemon.json），避免拉取超时。
4. 克隆官方仓库 https://github.com/zhengbaiyang/remote-desk（若服务器访问 GitHub 较慢，提供备选上传 server/ 目录的方法），进入仓库目录执行：
   bash server/deploy.sh
   按脚本提示确认服务器公网 IP（或域名），等待容器启动完成。
5. 部署完成后执行验证：
   - docker compose -f server/docker-compose.yml ps（确认容器状态为 Up）
   - curl -k https://127.0.0.1:11020/api/v1/health（确认返回 ok: true）
   - 指导我在本地电脑执行 curl -k https://<公网IP>:11020/api/v1/health 验证公网连通性。
6. 最后用清晰清单向我汇总：
   - 同步服务器地址（https://<公网IP>:11020）
   - 注册邀请码（SYNC_INVITE_CODE）
   - TLS 证书指纹（如有）
   - EasyTier 节点地址（tcp://<公网IP>:11010 / udp://<公网IP>:11010 / ws://<公网IP>:11011）
   - 重要备份提醒：务必备份 server/.env 与 server/data/sync/ 目录，后续迁移重装可直接还原。
""";

    public const string ZeroToHeroAliyunPrompt =
"""
我是零基础用户，想从零开始使用阿里云高校学生「云工开物」300 元无门槛优惠券，购买一台服务器并搭建属于自己的 RemoteDesk 私有组网与账号同步节点。请你作为耐心的手把手带教导师，分阶段一步步引导我完成，每次只推进 1~2 个清晰步骤，等我回复完成或发截图/输出后再继续下一步。

请覆盖以下完整流程（参考 RemoteDesk 官方指南 https://github.com/zhengbaiyang/remote-desk/blob/main/docs/aliyun-server-guide.md ）：
1. 阶段一：实名认证与领券
   - 指导我完成阿里云个人实名认证，进入高校计划「云工开物」（university.aliyun.com）通过支付宝联动学信网完成学生认证，领取 300 元无门槛优惠券。
   - 教我核对优惠券有效期、适用产品范围，以及确认是否仅限抵扣预付费（包年包月）实例。
2. 阶段二：服务器选型与避坑下单
   - 帮我对比两个推荐方案：
     A) 轻量应用服务器 2C2G 高峰值带宽套餐（最省心，大流量包）；
     B) ECS 经济型 e（2C2G）包年包月用券抵扣 + 公网带宽选「按使用流量」计费，峰值带宽拉高到 50~100 Mbps。
   - 明确提醒我：系统镜像选 Ubuntu 22.04/24.04 LTS 或 Alibaba Cloud Linux 3（不要选 Windows Server）；一定要勾选分配公网 IPv4；绝对不要买 1~3 Mbps 固定小水管带宽；结算时勾选 300 元券并取消自动续费。
3. 阶段三：控制台安全组与远程连接
   - 指导我找到公网 IP（不要看错私网 IP），在安全组或轻量防火墙放行入方向端口：11020/TCP、11010/TCP、11010/UDP、11011/TCP。
   - 教我通过阿里云 Workbench 网页终端或本地 SSH 登录服务器。
4. 阶段四：安装 Docker 与一键部署
   - 一步步教我安装 Docker、配置国内镜像加速器，克隆 https://github.com/zhengbaiyang/remote-desk 并运行 bash server/deploy.sh。
   - 帮我验证容器状态以及在本机访问 https://<公网IP>:11020/api/v1/health 是否成功。
5. 阶段五：费用防坑（必做）
   - 解释为什么领了 300 元券仍建议往阿里云账户存入 ¥20~¥50 现金余额（后付费按量公网流量通常不能用学生预付费券抵扣，零余额哪怕产生 1 分钱流量费也可能导致欠费停机）。
   - 教我在「费用与成本」里开启可用余额预警和月度预算告警，安心防超支。
6. 阶段六：RemoteDesk 客户端接入
   - 指导我在多台设备（Windows / Linux / macOS / 移动端）的 RemoteDesk「网络节点」中填入同步服务器地址和邀请码注册/登录，确认自动组网与 P2P 直连状态，并提醒备份 server/.env 与 server/data/sync/。

现在请先用简短友好的话开场，问我目前处于哪一步（例如：是否已经完成学生认证领券、或者已经下单买好服务器）。
""";

    public static IReadOnlyList<NetworkHelpPromptScenario> PromptScenarios { get; } =
    [
        new(
            "existing_server",
            ExistingServerDeployTitle,
            ExistingServerDeploySubtitle,
            ExistingServerDeployPrompt),
        new(
            "zero_to_hero_aliyun",
            ZeroToHeroAliyunTitle,
            ZeroToHeroAliyunSubtitle,
            ZeroToHeroAliyunPrompt),
    ];
}

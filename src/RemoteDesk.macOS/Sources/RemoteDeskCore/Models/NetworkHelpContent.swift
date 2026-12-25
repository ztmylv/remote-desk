import Foundation

public struct NetworkHelpStep: Identifiable, Equatable, Sendable {
    public let id: Int
    public let numberText: String
    public let title: String
    public let summary: String
    public let highlights: [String]

    public init(id: Int, numberText: String, title: String, summary: String, highlights: [String]) {
        self.id = id
        self.numberText = numberText
        self.title = title
        self.summary = summary
        self.highlights = highlights
    }
}

public struct NetworkHelpPromptItem: Identifiable, Equatable, Sendable {
    public let id: String
    public let title: String
    public let subtitle: String
    public let prompt: String

    public init(id: String, title: String, subtitle: String, prompt: String) {
        self.id = id
        self.title = title
        self.subtitle = subtitle
        self.prompt = prompt
    }
}

/// Shared self-hosted networking tutorial and AI Agent prompts reused by both macOS and iOS apps.
public enum NetworkHelpContent {
    public static let fullAliyunGuideURL = "https://github.com/zhengbaiyang/remote-desk/blob/main/docs/aliyun-server-guide.md"
    public static let deployCommand = "git clone https://github.com/zhengbaiyang/remote-desk.git && cd remote-desk && bash server/deploy.sh"

    public static let guideTitle = "自建组网与一键部署帮助"
    public static let guideSubtitle = "15 分钟拥有私有 EasyTier P2P 引导/中继与账号云同步节点；日常优先 P2P 直连，几乎零流量费。"

    public static let tutorialSteps: [NetworkHelpStep] = [
        NetworkHelpStep(
            id: 1,
            numberText: "01",
            title: "服务器选型与学生 300 元券防欠费",
            summary: "2 核 2G（2C2G）即完全够用，优先选择高带宽轻量应用服务器，或 ECS 经济型 e 包年 + 按使用流量计费（峰值 50~100 Mbps）。",
            highlights: [
                "高校全日制在校生可前往「阿里云云工开物」通过支付宝联动学信网认证领取 300 元无门槛券。",
                "系统镜像务必选 Ubuntu 22.04 / 24.04 LTS（64位）或 Alibaba Cloud Linux 3，勾选分配公网 IPv4，严禁选 1~3M 固定小水管，并关闭到期自动续费。",
                "300 元券通常仅抵扣包年包月实例，无法抵扣后付费流量：部署后建议向账户存入 ¥20~¥50 现金余额并开启余额与预算告警防止停机。"
            ]
        ),
        NetworkHelpStep(
            id: 2,
            numberText: "02",
            title: "安全组 / 防火墙放行必需端口",
            summary: "在阿里云控制台「安全组（ECS）」或「防火墙（轻量）」添加以下入方向（Ingress）放行规则（源地址 0.0.0.0/0）：",
            highlights: [
                "11020/TCP：RemoteDesk HTTPS 账号同步、邀请码注册与设备列表同步（必开）。",
                "11010/TCP + 11010/UDP：EasyTier P2P 打洞引导与私有中继主端口（TCP 和 UDP 都要开）。",
                "11011/TCP：EasyTier WebSocket（ws://）备用穿透通道（强烈建议开启）。"
            ]
        ),
        NetworkHelpStep(
            id: 3,
            numberText: "03",
            title: "安装 Docker、配置镜像加速并一键部署",
            summary: "通过阿里云 Workbench 网页终端或本地 SSH（ssh root@<公网IP>）登录服务器，安装 Docker 并配置国内镜像加速，然后执行一键脚本：",
            highlights: [
                "运行命令：git clone https://github.com/zhengbaiyang/remote-desk.git && cd remote-desk && bash server/deploy.sh",
                "脚本会自动生成自签名 HTTPS 证书、随机邀请码（SYNC_INVITE_CODE）与私有 EasyTier 子网密钥，并拉起全部容器。",
                "部署完成后执行 curl -sk https://127.0.0.1:11020/api/v1/health 验证健康状态，并妥善备份 server/.env 与 server/data/sync/。"
            ]
        ),
        NetworkHelpStep(
            id: 4,
            numberText: "04",
            title: "客户端填入同步地址与邀请码自动组网",
            summary: "在 Windows / macOS / Ubuntu / iOS / Android 的「网络节点 / 账号云同步」页面完成一次登录即可全端互通：",
            highlights: [
                "同步服务器地址填写 https://<你的公网IP>:11020，首次注册填入脚本输出的服务器邀请码。",
                "首次连接会通过 TOFU 机制校验并记住自签名证书 SHA-256 指纹，后续自动下发固定虚拟 IP（10.126.126.x）与子网密钥。",
                "在被控端开启后台守护服务后即可实现同账号免 PIN 自动配对、在线状态同步与跨网高刷远控。"
            ]
        )
    ]

    public static let existingServerPromptId = "existing-server"
    public static let existingServerDeployTitle = "已有服务器 · 一键托管部署"
    public static let existingServerDeploySubtitle = "适合已经拥有公网 Linux 服务器的用户，直接交给 AI Agent（如 Claude Code / Codex / Cursor 等）全自动部署并验通。"

    public static let existingServerDeployPrompt = """
    你是 RemoteDesk 私有组网与账号同步服务端的自动化部署助手。请帮我在已有的 Linux 服务器上完成 RemoteDesk 服务端一键托管部署与公网连通性验证。

    请严格按以下流程执行（不要跳过确认步骤）：

    1. **先向我收集连接信息**
       - 先向我询问：服务器公网 IP、SSH 登录方式（`root@IP` 密码 / SSH 密钥路径 / `~/.ssh/config` 别名 / 端口）以及操作系统版本。
       - 在获得我提供的连接信息前，不要猜测 IP 或凭空编造执行结果。

    2. **检查防火墙与必需端口**
       - 登录服务器后，检查系统防火墙（`ufw` / `firewalld`）和本机端口占用，确保放行以下入站端口：
         - `11020/TCP`（RemoteDesk HTTPS 账号与设备同步服务）
         - `11010/TCP` 和 `11010/UDP`（EasyTier P2P 引导与私有中继主端口）
         - `11011/TCP`（EasyTier WebSocket 备用通道）
       - 同时提醒我在云厂商控制台（安全组 / 轻量防火墙）核对这 4 条入方向放行规则。

    3. **安装 Docker 与国内镜像加速**
       - 检查 `docker` 与 `docker compose` 是否已安装；如未安装，自动安装 Docker Engine 与 Compose 插件。
       - 为 `/etc/docker/daemon.json` 配置可用的国内镜像加速源并重启 Docker，避免拉取镜像超时。

    4. **拉取仓库并运行一键部署脚本**
       - 执行：
         `git clone https://github.com/zhengbaiyang/remote-desk.git && cd remote-desk && bash server/deploy.sh`
       - 如目录已存在则先确认是否更新后再运行 `bash server/deploy.sh`。
       - 检查 `docker compose ps` 与容器日志，确认 `remotedesk-sync` 与 `easytier` 均处于健康运行状态。

    5. **本机与公网双重健康检查**
       - 在服务器本机执行 `curl -sk https://127.0.0.1:11020/api/v1/health` 验证服务响应正常。
       - 从外部公网访问 `https://<公网IP>:11020/api/v1/health` 验证安全组和防火墙已真正放通（若公网超时，明确指出排查云安全组 `11020/TCP`）。

    6. **整理最终接入清单与备份提醒**
       - 部署验通后，请清晰汇总输出给我：
         - 同步服务器地址：`https://<公网IP>:11020`
         - 注册邀请码：从 `server/.env` 读取的 `SYNC_INVITE_CODE`
         - HTTPS 证书 SHA-256 指纹（用于客户端首次 TOFU 核对）
         - 提醒我务必备份 `server/.env` 和 `server/data/sync/` 目录，防止重装后丢失账号和组网密钥。
    """

    public static let zeroToHeroPromptId = "zero-to-hero"
    public static let zeroToHeroAliyunTitle = "从零开始 · 阿里云 300 元券带教"
    public static let zeroToHeroAliyunSubtitle = "适合还没有服务器的零基础/高校学生用户，让 AI 每次只带做 1~2 步，手把手完成领券、选型防坑、部署与接入。"

    public static let zeroToHeroAliyunPrompt = """
    你是耐心的 RemoteDesk 阿里云自建节点新手导师。我现在还没有服务器，请你用「手把手带教」模式带我从零完成部署。

    【带教规则】
    - 每次回复只带我做 **1~2 个明确的小步骤**，并在结尾问我「这一步完成后请告诉我结果或截图，我们再进入下一步」，切忌一次性倾倒全部长文档。
    - 遇到容易踩坑或花冤枉钱的地方，主动用醒目提示帮我避坑。

    请严格按以下 7 个阶段循序渐进引导我：

    1. **阶段 1：阿里云学生认证与领取 300 元无门槛券**
       - 先问我是否是高校在校生 / 是否已有阿里云实名账号。
       - 引导完成阿里云个人实名认证，并前往「阿里云云工开物（university.aliyun.com）」通过支付宝联动学信网完成学生认证、领取 300 元无门槛券，并核对卡券适用产品与订单类型（确认是否仅限包年包月）。

    2. **阶段 2：服务器选型与下单防坑**
       - 指导选择 **2C2G（2核2G）** 即可：优先选高带宽轻量应用服务器，或选 ECS 经济型 e 包年包月 + 公网带宽选「按使用流量」且峰值拉到 **50~100 Mbps**。
       - 重点防坑提醒：
         - 镜像选 **Ubuntu 22.04 / 24.04 LTS（64位）** 或 **Alibaba Cloud Linux 3**（不要选 Windows）；
         - 必须勾选「分配公网 IPv4」；
         - **严禁选 1~3 Mbps 固定带宽小水管**（走中继会严重卡顿）；
         - 结算页确认勾选 300 元券，并**关闭到期自动续费**。

    3. **阶段 3：控制台安全组 / 防火墙放行端口**
       - 引导我找到公网 IP（区分公网 IP 与私网 IP），并在安全组 / 轻量防火墙添加入方向放行规则：
         - `11020/TCP`（账号同步服务）
         - `11010/TCP` 和 `11010/UDP`（EasyTier 主端口，TCP 和 UDP 都要开）
         - `11011/TCP`（EasyTier WS 备用通道）

    4. **阶段 4：连接服务器终端**
       - 引导我使用最简单的阿里云 **Workbench 网页终端** 或本地终端 `ssh root@<公网IP>` 成功登录服务器。

    5. **阶段 5：安装 Docker、一键部署与验通**
       - 引导安装 Docker 与国内镜像加速，运行：
         `git clone https://github.com/zhengbaiyang/remote-desk.git && cd remote-desk && bash server/deploy.sh`
       - 指导验证 `curl -sk https://127.0.0.1:11020/api/v1/health` 与公网 `/api/v1/health`，并帮我记录同步地址、邀请码和证书指纹，提醒备份 `server/.env` 与 `server/data/sync/`。

    6. **阶段 6：防欠费与费用告警（必做）**
       - 提醒我 300 元学生券通常无法抵扣按量流量费：引导我向阿里云账户存入 **¥20~¥50 现金余额**，并配置余额不足告警与月度预算告警，避免因几毛钱流量费导致服务器欠费停机。

    7. **阶段 7：RemoteDesk 客户端接入验证**
       - 引导我在 RemoteDesk 的「网络节点 / 账号云同步」填入 `https://<公网IP>:11020` 与邀请码完成注册登录，确认分配了 `10.126.126.x` 虚拟 IP 且设备间可互通。

    现在请从**阶段 1**开始向我打招呼并提出第一个问题吧！
    """

    public static let prompts: [NetworkHelpPromptItem] = [
        NetworkHelpPromptItem(
            id: existingServerPromptId,
            title: existingServerDeployTitle,
            subtitle: existingServerDeploySubtitle,
            prompt: existingServerDeployPrompt
        ),
        NetworkHelpPromptItem(
            id: zeroToHeroPromptId,
            title: zeroToHeroAliyunTitle,
            subtitle: zeroToHeroAliyunSubtitle,
            prompt: zeroToHeroAliyunPrompt
        )
    ]
}

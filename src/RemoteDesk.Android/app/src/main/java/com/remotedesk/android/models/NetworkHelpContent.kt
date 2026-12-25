package com.remotedesk.android.models

data class NetworkHelpPortRule(
    val port: String,
    val protocol: String,
    val purpose: String,
)

data class NetworkHelpStep(
    val number: Int,
    val title: String,
    val summary: String,
    val highlights: List<String>,
    val command: String? = null,
)

data class NetworkHelpPromptScenario(
    val id: String,
    val title: String,
    val compactLabel: String,
    val subtitle: String,
    val prompt: String,
)

object NetworkHelpContent {
    const val FULL_ALIYUN_GUIDE_URL =
        "https://github.com/zhengbaiyang/remote-desk/blob/main/docs/aliyun-server-guide.md"

    const val REPOSITORY_CLONE_URL =
        "https://github.com/zhengbaiyang/remote-desk.git"

    const val DEPLOY_COMMAND =
        "git clone https://github.com/zhengbaiyang/remote-desk.git && cd remote-desk && bash server/deploy.sh"

    const val EXISTING_SERVER_SCENARIO_ID = "existing_server"
    const val ZERO_TO_HERO_SCENARIO_ID = "zero_to_hero_aliyun"

    const val EXISTING_SERVER_DEPLOY_TITLE = "已有服务器 · 一键托管部署"
    const val ZERO_TO_HERO_ALIYUN_TITLE = "从零开始 · 阿里云 300 元券带教"

    const val TUTORIAL_INTRO =
        "自建私有组网节点只需 1 台 2C2G Linux 云服务器。日常绝大多数场景走 P2P 加密直连（几乎零流量费），遇到严格 NAT 时自动回退私有高带宽中继。"

    val requiredPorts: List<NetworkHelpPortRule> = listOf(
        NetworkHelpPortRule(
            port = "11020",
            protocol = "TCP",
            purpose = "HTTPS 账号云同步、邀请码注册与设备发现",
        ),
        NetworkHelpPortRule(
            port = "11010",
            protocol = "TCP + UDP",
            purpose = "EasyTier P2P 引导与私有中继主端口（TCP/UDP 均需放行）",
        ),
        NetworkHelpPortRule(
            port = "11011",
            protocol = "TCP",
            purpose = "EasyTier WebSocket 备用通道（适合封锁 UDP 的网络）",
        ),
    )

    val tutorialSteps: List<NetworkHelpStep> = listOf(
        NetworkHelpStep(
            number = 1,
            title = "服务器选型与阿里云 300 元学生券",
            summary = "2 核 2G（2C2G）Linux 服务器完全够用，优先选择高带宽轻量应用服务器，或 ECS 经济型 e（包年包月 + 按使用流量计费、峰值 50~100 Mbps）。",
            highlights = listOf(
                "高校全日制在校生可在阿里云「云工开物」完成实名 + 支付宝学信网认证，领取 300 元无门槛学生券抵扣主机费用。",
                "系统建议选 Ubuntu 22.04/24.04 LTS 或 Alibaba Cloud Linux 3；严禁选 1~3 Mbps 固定小带宽，结算时取消「自动续费」。",
                "防欠费提醒：300 元学生券通常无法抵扣后付费公网流量，购机后请往现金余额存入 ¥20~¥50 并开启余额预警与月度预算告警。",
            ),
        ),
        NetworkHelpStep(
            number = 2,
            title = "安全组 / 防火墙放行入方向端口",
            summary = "在阿里云 ECS 安全组或轻量应用服务器防火墙中，放行以下入方向（Ingress）端口；如服务器内部开启了 ufw 或 firewalld，也需同步放行。",
            highlights = listOf(
                "11020/TCP：账号云同步、邀请码注册与设备列表同步（必开）。",
                "11010/TCP+UDP：EasyTier P2P 节点发现、NAT 打洞辅助与私有中继（TCP 和 UDP 都要开）。",
                "11011/TCP：EasyTier WebSocket 备用通道，用于校园网或公司内网封锁 UDP 的场景。",
            ),
        ),
        NetworkHelpStep(
            number = 3,
            title = "安装 Docker、配置国内镜像并一键部署",
            summary = "通过 Workbench 或 SSH 登录服务器后安装 Docker Engine + Docker Compose，配置国内镜像加速源，然后执行仓库一键部署脚本。",
            highlights = listOf(
                "Ubuntu 可用阿里云源安装 Docker，并在 /etc/docker/daemon.json 配置国内镜像加速（如 docker.1ms.run、docker.xuanyuan.me 或阿里云 ACR 加速）后重启 Docker。",
                "运行脚本后核对自动探测的公网 IP 并回车确认，脚本会自动生成密钥、邀请码与 10 年期自签名 TLS 证书，最后打印开服结果卡片。",
                "请用 curl -k https://<公网IP>:11020/api/v1/health 验证公网连通性，并妥善备份 server/.env 与 server/data/sync/。",
            ),
            command = DEPLOY_COMMAND,
        ),
        NetworkHelpStep(
            number = 4,
            title = "客户端登录与多端自动组网",
            summary = "回到 RemoteDesk「网络与账号 / 网络节点」页面，填写同步服务器地址并完成邀请码注册，其余设备用同一账号密码登录即可自动组网。",
            highlights = listOf(
                "同步服务器地址填写 https://<你的公网IP>:11020，首次使用切换到「邀请码注册」填入用户名、密码与开服卡片中的邀请码。",
                "首次连接自签名 HTTPS 服务时，核对并确认 TOFU TLS 证书指纹即可完成安全绑定。",
                "登录成功后自动下发专属隔离虚拟子网、密钥与固定虚拟 IP（10.126.126.x），无需手动逐台配置组网密钥。",
            ),
        ),
    )

    val existingServerDeployPrompt: String = """
请你帮我在我已有的 Linux 云服务器上，全自动托管部署 RemoteDesk 自建账号同步与 EasyTier 私有组网服务端。

请严格按以下顺序执行：
1. 【先向我收集连接信息】
   在执行任何远程命令之前，先向我询问：
   - 服务器公网 IP（或已解析域名）
   - SSH 连接方式（SSH 别名、端口、用户名、密钥路径或密码；或我是否直接把终端输出发给你）
2. 【检查基础环境与端口】
   连上服务器后，检查操作系统版本（Ubuntu 22.04/24.04 LTS 或 Alibaba Cloud Linux 3 等），确保已安装 git、curl、openssl。
   检查并提醒我核对云厂商安全组/防火墙已放行入方向端口：
   - 11020/TCP（RemoteDesk HTTPS 账号同步）
   - 11010/TCP 和 11010/UDP（EasyTier P2P 引导与私有中继）
   - 11011/TCP（EasyTier WebSocket 备用通道）
   同时检查服务器系统防火墙（ufw 或 firewalld）：如果已启用，先确认 22/TCP 已放行，再放行 11020/tcp、11010/tcp、11010/udp、11011/tcp 并重载。
3. 【安装 Docker 并配置国内镜像加速】
   若未安装 Docker 或 docker compose 插件，请使用国内阿里云镜像源安装并启用开机自启。
   配置 /etc/docker/daemon.json 添加可用的国内 Docker 镜像加速源（如 https://docker.1ms.run、https://docker.xuanyuan.me），执行 daemon-reload 并重启 Docker，确认 docker --version 与 docker compose version 正常。
4. 【拉取代码并执行一键部署】
   克隆仓库并执行一键部署脚本：
   git clone https://github.com/zhengbaiyang/remote-desk.git && cd remote-desk && bash server/deploy.sh
   （如果服务器直连 GitHub 超时，请给我最简替代方案，例如本地上传 server/ 目录。）
   部署过程中确认 PUBLIC_HOST 为我的公网 IP 或域名。
5. 【端到端健康检查】
   部署完成后，分别验证：
   - docker compose -f server/docker-compose.yml ps（确认容器均为 Up）
   - 服务器本机执行 curl -k https://127.0.0.1:11020/api/v1/health
   - 外部公网执行 curl -k https://<我的公网IP>:11020/api/v1/health
   如果外部超时，请按容器 -> 本机端口 -> ufw/firewalld -> 云安全组的顺序帮我定位原因。
6. 【整理最终交接卡片】
   全部验证通过后，用清晰列表汇总给我：
   - 同步服务器地址（https://<公网IP>:11020）
   - 注册邀请码（SYNC_INVITE_CODE）
   - 自签名 TLS 证书 SHA-256 指纹（用于首次登录 TOFU 核对）
   - EasyTier 节点地址与备用手动参数
   - 重要备份提醒：务必妥善备份 server/.env 和 server/data/sync/（包含账号数据库、邀请码与 TLS 证书），避免重装或迁移时丢失数据。
    """.trimIndent()

    val zeroToHeroAliyunPrompt: String = """
我想从零开始搭建一套属于自己的 RemoteDesk 私有组网与账号同步服务器，目前还没有买服务器（我是高校学生或新手，准备使用阿里云高校计划 300 元无门槛学生券）。请你作为耐心的一对一带教老师，严格按照「每轮只教 1~2 个具体步骤 -> 等我反馈或发截图确认 -> 再进入下一步」的节奏，手把手带我完成全流程，不要一次性把所有步骤全部抛出来。

完整带教路线请覆盖以下 7 个阶段：
1. 【学生认证与领取 300 元无门槛券】
   指导我在阿里云官网完成个人实名认证，并进入高校计划「云工开物」（https://university.aliyun.com）通过支付宝授权联动学信网完成学生认证、领取 300 元无门槛券，并在「费用与成本 -> 卡券管理」核对有效期、适用产品以及是否仅限预付费抵扣。
2. 【服务器选型与避坑下单】
   指导我选择 2C2G（2 核 2G）配置，操作系统选 Ubuntu 22.04/24.04 LTS 或 Alibaba Cloud Linux 3（绝对不选 Windows Server）：
   - 方案 A（省心首选）：2C2G 高峰值带宽轻量应用服务器；
   - 方案 B（灵活按量）：ECS 经济型 e（包年包月用 300 元券抵扣 + 公网带宽选「按使用流量」，并将峰值带宽拉高到 50~100 Mbps）。
   重点避坑：严禁选择 1~3 Mbps 固定小带宽；必须勾选分配公网 IPv4；在结算页确认勾选 300 元优惠券，并且关闭「到期自动续费」。
3. 【控制台安全组 / 防火墙放行端口】
   带我在阿里云控制台找到真实公网 IP（区分 172.x.x.x 私网 IP），并在入方向放行：
   - 11020/TCP（RemoteDesk 账号同步）
   - 11010/TCP 和 11010/UDP（EasyTier P2P 与中继）
   - 11011/TCP（EasyTier WebSocket 备用通道）
4. 【连接服务器（Workbench 或本地 SSH）】
   带我通过阿里云控制台 Workbench 网页终端或本地 ssh root@<公网IP> 成功登录服务器（可选带我配置 SSH 免密快捷登录）。
5. 【安装 Docker、一键部署与公网验通】
   一步步带我检查 ufw/firewalld、安装 Docker + 配置国内镜像加速源、克隆 https://github.com/zhengbaiyang/remote-desk.git 并执行 bash server/deploy.sh，用 curl -k https://<公网IP>:11020/api/v1/health 验证内外网均返回 ok，并提醒我保存开服卡片与备份 server/.env、server/data/sync/。
6. 【防欠费必做：存入 ¥20~¥50 余额与双告警】
   向我说明学生券通常不能抵扣后付费流量账单、零余额会因几分钱流量费触发欠费停机，带我往阿里云现金余额充值 ¥20~¥50，并开启「余额预警（如 ¥10）」与「月度费用预算告警（如 ¥10~¥20）」。
7. 【RemoteDesk 客户端接入与多端验证】
   带我在 RemoteDesk 客户端填写同步服务器地址 https://<公网IP>:11020、用邀请码注册账号、核对首次 TOFU TLS 证书指纹，并在其他设备登录验证自动组网与在线主机同步。

现在请先用简短友好的话开场，并只给我第 1 步的操作指引，问我当前卡在哪一步（是否已有阿里云账号/是否已完成实名和学生认证）。
    """.trimIndent()

    val promptScenarios: List<NetworkHelpPromptScenario> = listOf(
        NetworkHelpPromptScenario(
            id = EXISTING_SERVER_SCENARIO_ID,
            title = EXISTING_SERVER_DEPLOY_TITLE,
            compactLabel = "已有服务器\n一键托管部署",
            subtitle = "已有 Linux 云服务器时，复制后发给 AI Agent（如 Claude Code / Codex / Cursor / OpenClaw）自动完成检查、部署与验通。",
            prompt = existingServerDeployPrompt,
        ),
        NetworkHelpPromptScenario(
            id = ZERO_TO_HERO_SCENARIO_ID,
            title = ZERO_TO_HERO_ALIYUN_TITLE,
            compactLabel = "从零开始\n阿里云 300 元券带教",
            subtitle = "还没有服务器或零基础时，复制给 AI 助手，按每次 1~2 步的节奏手把手完成领券买机、部署与防欠费设置。",
            prompt = zeroToHeroAliyunPrompt,
        ),
    )
}

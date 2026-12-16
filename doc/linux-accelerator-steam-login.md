# Linux 启用网络加速后 Steam 卡在 Logging in 的排障指南

在 Linux 上启用 Watt Toolkit（Steam++）网络加速后，部分用户会遇到 Steam 客户端卡在
`Logging in` 界面、但连接仍有流量，浏览器访问网页却正常的现象。关闭加速后可正常登录。
本文整理社区验证过的两类根因与对应处理办法。

> 相关讨论：[#3523 Linux启用加速后Steam登录卡在Logging in的解决方案](https://github.com/BeyondDimension/SteamTools/issues/3523)

## 现象

- Steam 客户端卡在 `Logging in`，长时间无响应。
- 使用 `ss -tnp | grep -i steam` 可见 Steam 反复连接本地地址（如 `127.0.0.1:443`）。
- 浏览器访问 Steam 网页正常，只有客户端登录失败。
- 退出加速后登录恢复正常。

## 方案一：将加速证书安装到系统信任库

加速使用本地 HTTPS 反向代理，若其根证书未被系统信任，Steam 客户端在 TLS 握手阶段校验失败，
表现为反复重连。把证书导入系统信任库即可解决。证书默认位于：

```
~/.local/share/Steam++/Plugins/Accelerator/SteamTools.Certificate.cer
```

### 使用 p11-kit 的发行版

```sh
pkexec trust anchor --store ~/.local/share/Steam++/Plugins/Accelerator/SteamTools.Certificate.cer
```

或按发行版手动安装：

**Arch 系（Arch Linux、SteamOS、Manjaro、EndeavorOS）**

```sh
steampp_username=$(whoami)
pkexec sh -c "cp /home/$steampp_username/.local/share/Steam++/Plugins/Accelerator/SteamTools.Certificate.cer /etc/ca-certificates/trust-source/anchors/ ; update-ca-trust"
```

**RedHat 系（Fedora、RHEL、RockyLinux）**

```sh
steampp_username=$(whoami)
pkexec sh -c "cp /home/$steampp_username/.local/share/Steam++/Plugins/Accelerator/SteamTools.Certificate.cer /etc/pki/ca-trust/source/anchors ; update-ca-trust"
```

### 不使用 p11-kit 的发行版（Debian / Ubuntu）

先将证书复制到 `/usr/local/share/ca-certificates`（目录不存在请先创建），再刷新证书缓存：

```sh
sudo cp ~/.local/share/Steam++/Plugins/Accelerator/SteamTools.Certificate.crt /usr/local/share/ca-certificates/
sudo update-ca-certificates
```

之后完全退出并重新启动 Steam 客户端再试。

## 方案二：检查 hosts 劫持条目

若证书已受信任但仍卡登录，可能是加速写入的 hosts 条目把 Steam 的登录/API 域名劫持到本地，
而本地反代对该域名的 HTTP/2 转发不完整，导致 TLS 握手后拿不到应用层响应。排查步骤：

1. 查看 hosts 中是否存在 Steam 相关劫持条目：

   ```sh
   grep -i steam /etc/hosts
   ```

2. 若看到类似 `127.0.0.1 api.steampowered.com` 的条目，将其注释掉（在行首加 `#`）。

3. 完全退出 Steam 后重新启动。

> 该办法由 issue #3523 中的用户实测：仅注释 `api.steampowered.com` 一条即可恢复登录。
> 若仍需加速访问 Steam 网页，可只在需要登录时临时注释对应条目。

## 仍无法解决

若以上两种方法均无效，请在 issue #3523 补充以下信息，便于进一步定位：

- 发行版及版本、`SteamTools.Certificate` 证书文件后缀（`.cer` / `.crt`）
- `ss -tnp | grep -i steam` 的输出
- `/etc/hosts` 中与 steam 相关的条目
- 加速的工作模式（System / Host）

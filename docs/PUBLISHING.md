# 发布与上架指南

本文说明如何把 `dsh-asklens` 放到 GitHub、发布到 npm，并让它出现在 DSH 的社区插件目录中。

> 记录时间：2026-12，DSH 0.2.x 系列。DSH 的插件市场和目录来源仍在演进；实际操作时请以 DSH、1024Store 和 dshfind 的最新说明为准。

## 先说结论

截至本文记录时，**DSH 没有官方集中插件商店**。DSH Desktop 内置的是 **Community Market（社区市场）**：

- Community Market 本身没有默认目录，用户在「发现」页里添加索引源；
- 目录来源（例如 1024Store、dshfind）负责发现和展示插件；
- 用户选择条目后，Community Market 从 **npm 官方 registry 的 `latest`** 读取包，确认包名一致、版本是精确的稳定版本，并且 manifest 声明了合法的 `dsh.bundle.patch`，才提供一键安装；
- 没有发布到 npm 的插件仍然可以被目录收录和浏览，但不能获得 Community Market 的一键安装。

所以要让插件「能上架、能被搜索、能一键安装」，最小闭环是：

1. 创建公开的 GitHub 仓库；
2. 把插件发布到 npm；
3. 在 GitHub 仓库加上 `dsh-plugin` topic；
4. 让 1024Store 或 dshfind 的目录发现它；
5. 用户在 DSH 的社区市场里添加对应索引源后即可搜索、安装。

## 一、发布前准备

### 1. 确认包名

当前包名是 `dsh-asklens`。发布前确认它没有被占用：

```powershell
npm view dsh-asklens version --registry=https://registry.npmjs.org
```

如果返回 404，通常说明该名字可用。若以后改包名，需要同步修改：

- `package.json` 的 `name`；
- 安装命令和 README 中的包名；
- `cordis.patch.yml` 里的 `name`（Host 插件行引用的包名）；
- 1024Store / dshfind 的条目信息。

### 2. 填写仓库和作者信息

创建 GitHub 仓库后，建议在 `package.json` 中补齐：

```json
{
  "repository": {
    "type": "git",
    "url": "https://github.com/whstr4539/dsh-asklens.git"
  },
  "homepage": "https://github.com/whstr4539/dsh-asklens#readme",
  "bugs": {
    "url": "https://github.com/whstr4539/dsh-asklens/issues"
  }
}
```

同时确认 `author`、`contributors` 和 `LICENSE` 中的版权归属符合你的预期。本项目基于 `sunclxxx/dsh-select`（MIT），原版权声明应保留；你可以在 README 和 LICENSE 中补充自己的维护者版权。

### 3. 检查 manifest 和展示资源

插件市场会读取包的显示元数据。当前仓库已经准备好：

- `package.json` 的 `dsh.bundle.patch: "./cordis.patch.yml"`；
- `locale/zh.json`、`locale/en.json` 中的 `meta.title` 和 `meta.description`；
- `icon.svg`（原创机器人头线稿）；
- `exports` 中的 `./locale/*.json` 和 `./icon`；
- `files` 中包含 `locale/*.json`、`icon.svg`、`lib`、`native`、`cordis.patch.yml` 等。

发布前检查文件清单：

```powershell
npm pack --dry-run
```

确认输出里包含 `icon.svg`、`locale/en.json`、`locale/zh.json`、`lib/`、`native/` 和 `cordis.patch.yml`，并且没有把本地 exe、日志、`.env` 或测试机器路径带进去。

### 4. 跑测试并更新版本

```powershell
npm test
```

发布新版本前更新 `package.json` 的 `version`，并写清楚变更内容。版本号建议遵循 SemVer。DSH 的安装逻辑会优先使用 npm 的 `latest` 稳定版本；预发布版本不要占用 `latest`。

## 二、创建并上传 GitHub 仓库

如果仓库还没有初始化：

```powershell
git init -b main
git add .
git commit -m "chore: initial commit"
```

在 GitHub 上新建一个 **public** 仓库，然后把本地提交推上去：

```powershell
git remote add origin https://github.com/whstr4539/dsh-asklens.git
git push -u origin main
```

推荐在仓库设置里：

- 确认仓库是 Public，而不是 Private；
- 添加 topic：`dsh-plugin`；
- 如需要，开启 Issues；
- 保护 `main` 分支，要求通过 Pull Request 和 CI 后再合并（可选）。

GitHub 的 `dsh-plugin` topic 是 dshfind 和 1024Store 自动发现插件的重要入口。没有它，人工 PR 也可能可以收录，但自动发现和搜索会受影响。

## 三、发布到 npm

1. 登录 **npm 官方 registry** 的账号：

```powershell
npm login --registry=https://registry.npmjs.org
```

> 本机 npm 配置如果指向国内镜像（例如 `registry.npmmirror.com`），直接执行 `npm login` / `npm publish` 会登录或发布到镜像，而 DSH Community Market 只读取 `https://registry.npmjs.org` 的 `latest`。本项目的 `package.json` 已设置 `publishConfig.registry` 为官方 registry，但登录仍要显式指定官方 registry。

2. 确认当前登录身份：

```powershell
npm whoami --registry=https://registry.npmjs.org
```

3. 发布公开包：

```powershell
npm publish
```

本项目在 `package.json` 里设置了 `publishConfig.access: "public"` 和 `publishConfig.registry: "https://registry.npmjs.org/"`，并且包名没有 scope；如果你改成 scoped 包（例如 `@your-name/dsh-asklens`），需要确保 registry 上包也是公开的。

4. 发布后检查：

```powershell
npm view dsh-asklens version --registry=https://registry.npmjs.org
npm view dsh-asklens dsh --registry=https://registry.npmjs.org
npm view dsh-asklens repository --registry=https://registry.npmjs.org
```

如果 `dsh.bundle.patch` 能读到，并且 `latest` 是稳定的精确版本，Community Market 就具备了自动安装这个包的基础条件。

> 发布到 npm 后，用户可以直接在 DSH 终端运行：
>
> ```powershell
> dsh plugin --profile web add dsh-asklens@latest
> ```
>
> DSH Desktop 的 `desktop` profile 由桌面端管理，请通过「插件 → 添加插件 → 安装第三方插件」安装；不要对 `desktop` 直接运行 CLI 的 `add`。

## 四、让 DSH 社区市场发现它

### DSH Community Market 的机制

DSH Desktop 的「插件 → 发现」标签页只显示用户添加的索引源。要让用户看到你的插件，需要至少一个目录源收录它。

当前常见来源：

- **1024Store**：`deepseek1024.com` / `imsai-sh/awesome-deepseek-harness-plugins`；
- **dshfind**：`dshfind.com` / `hikariming/dshfind`。

用户添加索引源后即可在 DSH 中搜索、查看详情并一键安装。不要把「出现在 npm」误认为「自动出现在所有 DSH 用户的发现页」——还需要目录源收录，并且用户添加对应来源。

### 1024Store

1024Store 的目录会：

- 自动扫描带 `dsh-plugin` topic 的公开 GitHub 仓库；
- 校验仓库里的 `package.json` 是否声明了合法的 `dsh.bundle.patch`，并检查补丁文件是否真的存在于仓库。

推荐同时做两件事：

1. 给 GitHub 仓库加 `dsh-plugin` topic；
2. 发一个只新增 `catalog/plugins/whstr4539--dsh-asklens.json` 的 PR，为插件提供分类和中英文描述。

目录条目示例（替换占位符）：

```json
{
  "$schema": "../schema/plugin.schema.json",
  "id": "whstr4539/dsh-asklens",
  "name": "dsh-asklens",
  "repository": "https://github.com/whstr4539/dsh-asklens",
  "category": "tools",
  "description": {
    "en": "Windows selection and screenshot Q&A plugin for DeepSeek Harness.",
    "zh": "DeepSeek Harness 的 Windows 划词、截图问答与翻译插件。"
  },
  "added": "2026-12-21"
}
```

提交前阅读 1024Store 的最新 [CONTRIBUTING.md](https://github.com/imsai-sh/awesome-deepseek-harness-plugins/blob/main/CONTRIBUTING.md)。要点：

- `id` 是 `owner/repository`（单包仓库），不是 npm 包名；
- 文件名由完整 `id` 规范化得到，例如 `catalog/plugins/owner--repo.json`；
- 一个新增 PR 只能改这一个新增 JSON 文件，不能改 README、脚本或工作流；
- PR 的静态检查会读取公开 GitHub 仓库，确认 manifest 和 patch 存在；
- 非草稿的新增条目 PR 在静态检查通过后会自动合并，合并后 CI 会同步到网站并刷新目录 README；
- 没有发布 npm 包不会阻止收录，但会显示为只能浏览、没有一键安装；发布 npm 后目录会自动探测。

也可以使用 1024Store 提供的 Agent Skill 辅助创建目录 PR：

```powershell
npx skills add imsai-sh/awesome-deepseek-harness-plugins --skill submit-dsh-plugin -g
```

然后用对应 Agent 检查并提交；也可以按 CONTRIBUTING 手动提交。

### dshfind

dshfind 从 GitHub topic [`dsh-plugin`](https://github.com/topics/dsh-plugin) 自动聚合插件，每天同步两次：

- 仓库必须公开；
- 给仓库加上 `dsh-plugin` topic；
- 等下一次同步后搜索插件；如果两次同步后仍然没有，可在 dshfind 仓库开 issue 询问是否被过滤。

dshfind 的描述来自仓库元数据；把 GitHub 仓库的 description 和 README 写清楚，有助于展示。dshfind 不需要单独的收录 PR。

### 在 DSH 中验证

1. 打开 DSH Desktop 的「插件 → 发现」；
2. 添加 1024Store 或 dshfind 的索引源（按其网站当前提示）；
3. 搜索 `AskLens` 或 `dsh-asklens`；
4. 确认详情里的仓库、npm 包和版本；
5. 点击安装并验证插件可用。

如果 DSH 版本较旧，可能需要在「实验性插件」里启用「自定义插件市场」后才会出现「发现」标签页。

## 五、版本更新流程

后续发布新版本时：

1. 修改代码和 README；
2. 更新 `package.json` 的 `version`；
3. 跑完整测试；
4. `git commit` 并打标签，例如 `v2.4.0`；
5. `npm publish`；
6. 推送 GitHub 和 tag；
7. 如果目录条目的分类或描述需要改，再向 1024Store 发只修改对应条目 JSON 的 PR（这类 PR 需要维护者人工审核）；
8. dshfind 会随 GitHub 同步自动更新；
9. 已安装用户会在 DSH 插件管理器中看到可更新版本。Community Market 的更新来自 npm 的稳定版本，不需要每次发版都重新提交目录条目。

## 六、发布检查清单

- [ ] `package.json` 的 `name`、`version`、`repository`、`homepage`、`bugs` 已确认；
- [ ] `author`、`contributors`、LICENSE 归属已确认；
- [ ] `dsh.bundle.patch` 存在且指向 `cordis.patch.yml`；
- [ ] `icon.svg`、`locale/zh.json`、`locale/en.json` 在包里；
- [ ] `npm pack --dry-run` 不含 exe、日志、`.env`、绝对路径；
- [ ] `npm test` 通过；
- [ ] GitHub 仓库为 Public，且加了 `dsh-plugin` topic；
- [ ] npm `latest` 是稳定版本，并能读到 `dsh` 字段；
- [ ] 1024Store / dshfind 已能搜索到；
- [ ] 在 DSH 的社区市场索引源中实际完成一次安装测试。

## 参考

- [1024Store 收录贡献指南](https://github.com/imsai-sh/awesome-deepseek-harness-plugins/blob/main/CONTRIBUTING.md)
- [dshfind 提交说明](https://github.com/hikariming/dshfind)
- [DeepSeek Harness](https://github.com/deepseek-ai/deepseek-harness)
- 本机 DSH 0.2.x 内置的 DSH Community Market 文档（`dsh-community-market`）

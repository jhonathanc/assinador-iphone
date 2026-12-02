# Compilação e instalação no iOS

## Ferramentas e compatibilidade

| Item | Versão do projeto |
| --- | --- |
| SDK .NET | 10.0.401 no CI, com roll-forward local limitado a patches da mesma faixa |
| Workload .NET iOS | conjunto 10.0.401, bindings iOS 26.5.10318 |
| MAUI Controls | 10.0.110 |
| Xcode | 26.6, SDK iOS 26.5 |
| Runner do GitHub | `macos-26`, Apple Silicon |
| Aplicativo | `net10.0-ios`, iOS mínimo 16.4, ARM64 |
| iText e adaptador | NuGet 9.6.0, com BouncyCastle.Cryptography 2.6.2 |

O SDK do Xcode define as APIs usadas para compilar. `SupportedOSPlatformVersion` define a versão mínima do sistema. O Xcode 26.6 suporta depuração em iOS 15 ou mais recente. A compilação do IPA usa `ios-arm64` com iOS mínimo 16.4. O iPhone 8 com iOS 16.7.16 está no intervalo configurado. [Release do workload .NET iOS](https://github.com/dotnet/macios/releases/tag/dotnet-10.0.1xx-xcode26.5-10318) · [Notas do Xcode 26.6](https://developer.apple.com/documentation/xcode-release-notes/xcode-26_6-release-notes) · [Imagem macOS do GitHub](https://github.com/actions/runner-images/blob/main/images/macos/macos-26-arm64-Readme.md)

O MAUI nativo e o runtime Mono em Release usam AOT para dispositivo. O projeto mantém trimming parcial e desativa o interpretador em Release. AOT nativo completo (`PublishAot=true`) é outro modo de publicação e fica fora desta configuração. O iText disponibiliza binários .NET Standard 2.0 e documenta avanços de compatibilidade com MAUI e AOT. A inicialização do adaptador é explícita. O teste nativo em Release pode ser executado em um Mac usando os comandos em [Testes](TESTES.md). [Runtime do MAUI](https://learn.microsoft.com/dotnet/maui/deployment/runtimes-compilation?view=net-maui-10.0) · [iText 9.6.0](https://www.nuget.org/packages/itext/9.6.0) · [Adaptador 9.6.0](https://www.nuget.org/packages/itext.bouncy-castle-adapter/9.6.0) · [Notas sobre MAUI e AOT no iText](https://kb.itextpdf.com/itext/release-itext-core-9-2-0)

## Windows 11 e GitHub Actions

Instale o SDK .NET 10 pelo instalador oficial ou pelo Visual Studio e confira `dotnet --list-sdks`. No Windows é possível editar C#, XAML e executar o núcleo. O build nativo pode ser feito por um Mac conectado (Pair to Mac) ou no GitHub Actions. [SDK .NET 10](https://dotnet.microsoft.com/download/dotnet/10.0) · [Pair to Mac](https://learn.microsoft.com/dotnet/maui/ios/pair-to-mac?view=net-maui-10.0)

Um push que altera o app iOS, o núcleo, os recursos incluídos ou o workflow aciona uma compilação ARM64. Quando o workflow estiver na branch padrão do repositório, também será possível iniciá-lo em **Actions → iOS CI → Run workflow**. Cada execução compila uma vez e publica um IPA. Para rodar os testes portáveis ou de simulador, use os comandos em [Testes](TESTES.md). [Execução manual de workflows](https://docs.github.com/en/actions/how-tos/manage-workflow-runs/manually-run-a-workflow)

Com **signed_ipa** desmarcado, baixe o artefato **assinador-iphone-ipa** e abra o arquivo `assinador-iphone-arm64.ipa` no Sideloadly. A ferramenta assina e provisiona o pacote para instalação no iPhone.

Em um Mac ARM64, execute a partir da raiz do repositório para empacotar o IPA sem assinatura:

```bash
export DEVELOPER_DIR=/Applications/Xcode_26.6.app/Contents/Developer
dotnet workload install ios maui-ios --version 10.0.401
dotnet build Assinador.iOS/Assinador.iOS.csproj -c Release -r ios-arm64 \
  -p:EnableCodeSigning=false -p:CodesignRequireProvisioningProfile=false
payload="$(mktemp -d)/Payload"
mkdir -p "$payload" artifacts/ipa
ditto Assinador.iOS/bin/Release/net10.0-ios/ios-arm64/Assinador.app "$payload/Assinador.app"
ditto -c -k --keepParent "$payload" artifacts/ipa/assinador-iphone-arm64.ipa
```

## Gerar IPA assinado

1. No Apple Developer Program, crie o App ID explícito `com.jhonju.assinador` e o certificado Apple adequado ao canal de distribuição.
2. Exporte o certificado Apple e sua chave para um PKCS#12 protegido e gere o perfil `.mobileprovision` correspondente ao App ID e ao certificado.
3. Crie o ambiente `ios-signing` no repositório e configure `IOS_CERTIFICATE_BASE64`, `IOS_CERTIFICATE_PASSWORD` e `IOS_PROFILE_BASE64`. As duas variáveis Base64 contêm o conteúdo integral dos arquivos Apple codificado em uma linha. Configure o acesso ao ambiente de acordo com a política do repositório.
4. Execute manualmente **iOS CI** com **signed_ipa** marcado. Com o perfil aceito, o workflow disponibiliza **assinador-iphone-ipa-assinado**.

Use apenas credenciais Apple de assinatura de código nesses segredos. O certificado A1 pessoal é importado no iPhone pela interface do assinador. Para publicação manual no Mac com o certificado e o perfil instalados:

```bash
dotnet publish Assinador.iOS/Assinador.iOS.csproj -f net10.0-ios -c Release -r ios-arm64 \
  -p:ArchiveOnBuild=true -p:BuildIpa=true \
  -p:CodesignKey="Apple Distribution: NOME (TEAMID)" -p:CodesignProvision="UUID-DO-PERFIL"
```

[Microsoft Learn sobre publicação de IPA](https://learn.microsoft.com/dotnet/maui/ios/deployment/publish-cli?view=net-maui-10.0)

## Opções de instalação no iPhone 8

- **TestFlight**. A Apple disponibiliza TestFlight para iOS 16.0 ou posterior. Esse caminho dispensa o Modo de Desenvolvedor do aparelho. Use o perfil App Store, envie a versão assinada ao App Store Connect por Transporter ou ferramenta oficial e atribua a versão à equipe interna ou a um grupo externo. Testadores externos podem exigir análise beta. Aceite o convite no iPhone e instale pelo TestFlight. Exige inscrição no Apple Developer Program, acesso ao App Store Connect e revisão das condições de distribuição AGPL. [App TestFlight](https://apps.apple.com/br/app/testflight/id899247664) · [Distribuição beta](https://developer.apple.com/testflight/)
- **Ad Hoc**. Registre o UDID do iPhone no portal Apple, gere um perfil Ad Hoc que inclua esse aparelho e assine com Apple Distribution. A Apple orienta ativar o Modo de Desenvolvedor para executar um IPA instalado por Apple Configurator ou Device Hub. Esse fluxo requer um Mac com acesso ao aparelho. [Registrar dispositivos e distribuir para teste](https://developer.apple.com/documentation/xcode/distributing-your-app-to-registered-devices)
- **Desenvolvimento com Xcode**. Use Apple Development e um perfil com o UDID. Emparelhe o aparelho com um Mac, aceite **Confiar** quando solicitado e abra **Ajustes → Privacidade e Segurança → Modo de Desenvolvedor**. Ative, reinicie e confirme no iPhone. A Apple indica que a opção aparece depois de iniciar o pareamento com o Xcode. Um Mac remoto serve para build e upload, enquanto o pareamento exige que o Mac tenha acesso ao iPhone. [Ativar o Modo de Desenvolvedor](https://developer.apple.com/documentation/xcode/enabling-developer-mode-on-a-device)
- **Teste pessoal com conta Apple gratuita**. O Xcode pode gerenciar a assinatura de desenvolvimento com a equipe **Personal Team**. O perfil expira após sete dias. No ambiente Windows verificado, o Visual Studio 2026 requer um host Mac para a implantação do MAUI. O Hot Restart do Visual Studio 2022 cobre builds Debug e exige inscrição no Apple Developer Program. [Equipes pessoais no Xcode](https://developer.apple.com/help/account/basics/about-your-developer-account/) · [Implantação local com Hot Restart](https://learn.microsoft.com/dotnet/maui/ios/hot-restart?view=net-maui-10.0)
- **Simulador**. Use um Mac, o Xcode e o ZIP do simulador ou o build local. Rode `xcrun simctl install booted /caminho/Assinador.app`. O simulador valida a arquitetura e o SDK da imagem macOS, além das integrações previstas. O iPhone 8 exige validação física separada.

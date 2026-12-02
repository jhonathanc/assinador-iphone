# Testes

O workflow iOS gera o IPA. Execute os testes localmente com os comandos abaixo.

## Núcleo portável

```powershell
dotnet restore Assinador.Tests/Assinador.Tests.csproj --locked-mode
dotnet run --project Assinador.Tests/Assinador.Tests.csproj -c Release --no-restore -- -xml Assinador.Tests/TestResults/core.xml
```

Os testes usam certificados e PDFs sintéticos gerados na execução. A suíte cobre coassinatura RSA e ECDSA, subfiltro CAdES, integridade anterior e posterior, preservação dos bytes, retângulo visível nas quatro rotações com CropBox deslocado, DocMDP, FieldMDP, PDF protegido, PDF inválido, falha, cancelamento e preservação de destinos existentes. A suíte PKIX cobre caminho válido, raiz desconhecida, política, LCR fora da vigência, erro de assinatura, emissor e escopo, extensão crítica, reuso de cache, falhas de rede, bloqueio por revogação e extração de identidade.

O runner xUnit v3 funciona no próprio processo e gera XML. A variável `ASSINADOR_PDFSIG_OUTPUT` define o caminho de uma cópia sintética para validação independente. No Ubuntu com Poppler:

```bash
mkdir -p artifacts/core
ASSINADOR_PDFSIG_OUTPUT="$PWD/artifacts/core/coassinado.pdf" \
  dotnet run --project Assinador.Tests/Assinador.Tests.csproj -c Release
pdfsig -nocert artifacts/core/coassinado.pdf
```

Espere duas assinaturas válidas. `-nocert` desativa a checagem de confiança do certificado sintético durante a verificação independente. A análise local também pode extrair cada `/ByteRange` e verificar o CMS correspondente com `openssl cms -verify -binary -inform DER -noverify`. Para verificar um certificado real de uma cadeia reconhecida, o VALIDAR é um serviço externo e voluntário. A decisão de enviar qualquer PDF a esse serviço é do titular do documento.

## Simulador Release

`Services/NativeSmoke.cs` só é incluído com `NativeSmokeTest=true`. Usa o bundle separado `com.jhonju.assinador.smoke` e gera PKCS#12 temporários em memória. O processo termina e a aplicação reinicia entre as fases de importação e assinatura. As duas fases verificam senha incorreta, formato corrompido, ausência de chave, duplicidade, múltiplas identidades, validade, CA, importação RSA e ECDSA, intermediário, recuperação do Keychain, assinatura externa, verificação de coassinatura, visualização e exclusão. O script coleta marcadores e PDF sintético.

```bash
dotnet build Assinador.iOS/Assinador.iOS.csproj -c Release -r iossimulator-arm64 \
  -p:NativeSmokeTest=true -p:ApplicationId=com.jhonju.assinador.smoke -o artifacts/smoke
bash scripts/simulator-smoke.sh artifacts/smoke/Assinador.app artifacts/smoke-results
```

## Dispositivo físico

Validar em iPhone 8 com iOS 16.7.16 e repetir em um iPhone com iOS recente:

1. Instalar o Release assinado pelo canal escolhido e abrir pelo ícone e pelo app Arquivos.
2. Importar dois PKCS#12 sintéticos, conferir os dados, fechar o app, reiniciar e verificar que ambos permanecem disponíveis.
3. Assinar com RSA, reabrir a saída e coassinar com ECDSA, escolhendo a identidade explicitamente a cada vez. Conferir integridade depois da reabertura.
4. Validar navegação, toque, arraste e redimensionamento em CropBox deslocado e quatro rotações. Conferir posição, orientação e arte do selo no PDF final.
5. Cancelar nos seletores e durante LCR. Usar primeiro uma pasta local e depois um provedor externo autorizado. Repetir a cópia no mesmo destino para observar a numeração e a preservação dos arquivos existentes.
6. Bloquear/desbloquear o dispositivo durante o teste de Keychain. Excluir uma identidade e confirmar disponibilidade da outra. Avaliar separadamente o comportamento da reinstalação.
7. Com acesso autorizado a um A1 de teste real, conferir a cadeia e as LCRs dos pontos publicados, com rede e sem rede. Evite guardar o A1 ou PDFs de usuário em relatórios.
8. Em um aparelho com código configurado, assinar com Touch ID ou Face ID e repetir imediatamente. O iOS deve solicitar nova confirmação a cada assinatura. Testar também com apenas o código configurado e cancelar o aviso do sistema. O cancelamento deve preservar o original e deixar o destino sem uma nova cópia. Em um aparelho de teste sem código, verificar que a assinatura é bloqueada e o app informa como liberar o recurso.

O arquivo [MIGRACAO.md](MIGRACAO.md) registra os resultados efetivamente executados.

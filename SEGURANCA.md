# Segurança e privacidade

## Identidades A1

`SecImportExport.ImportPkcs12` chama `SecPKCS12Import` em memória. O código verifica quantas identidades a plataforma entregou, analisa o certificado e assina um desafio aleatório que é verificado com a chave pública. A importação valida uso, algoritmo, datas e condição de titular. Uma cadeia incompleta é informada ao usuário e é avaliada novamente ao assinar. Os intermediários retornados pela importação são guardados com os certificados correspondentes.

`SecIdentityCopyPrivateKey` é acessado via P/Invoke para obter o `SecKey` sem exportar sua representação. O app grava explicitamente a chave por referência com `SecItemAdd`. A cadeia pública fica em um registro separado do Keychain, indexado pelo SHA-256 do DER do titular. A referência privada usa uma tag específica da identidade no grupo privado do aplicativo. A recuperação e a exclusão usam essa tag, com classe de chave privada. Cada registro guarda seus próprios intermediários, permitindo excluir uma identidade independentemente das demais. A persistência é testada imediatamente por nova consulta e desafio. Falhas ou interrupções entre as duas operações deixam o registro indisponível para assinar até exclusão ou nova importação.

Os itens usam `WhenUnlockedThisDeviceOnly` e sincronização desativada. A senha fica temporariamente em memória como texto do controle e uma string imutável. A interface limpa o campo e descarta a referência ao processo de importação. O buffer gerenciado do PKCS#12 é fixado durante a chamada nativa e zerado após uso. A importação lê o arquivo no local fornecido pelo seletor. O aplicativo persiste somente a chave no Keychain e a cadeia pública. A proteção de chaves A1 importadas é oferecida pelo Keychain do iOS.

O iOS pode manter itens do Keychain após apagar o app. Se isso ocorrer, uma reinstalação com a mesma identidade de assinatura e o mesmo grupo de acesso pode tornar os registros disponíveis novamente. A política do sistema pode variar. Exclua certificados na área **Certificados Digitais** quando a intenção for apagar as chaves importadas. A alteração da equipe de provisionamento pode tornar os itens anteriores inacessíveis.

Para cada assinatura de PDF, o aplicativo usa um novo `LAContext` com a política `DeviceOwnerAuthentication` antes de recuperar a chave privada. O iOS confirma a identidade por Face ID, Touch ID ou código de desbloqueio. Cancelar ou falhar na autenticação impede a assinatura. Essa confirmação é aplicada pelo fluxo do app e vale também para os certificados já importados. Certificados A3 físicos, tokens e chaves em nuvem exigem provedores próprios de chaves. A interface `IExternalSignature` permite implementar esses provedores em uma fase posterior.

[Apple Security e importação PKCS#12](https://developer.apple.com/documentation/security/importing-an-identity) · [Acessibilidade no Keychain](https://developer.apple.com/documentation/security/restricting-keychain-item-accessibility) · [Grupos do Keychain](https://developer.apple.com/documentation/xcode/configuring-keychain-sharing)

## Confiança e revogação

Bouncy Castle 2.6.2 constrói um caminho PKIX com datas, restrições, uso e extensões, limitado às âncoras oficiais incluídas. Os intermediários apresentados pelo usuário auxiliam a construção. A raiz Gov.br de referência é comparada pelo SHA-256 do certificado em DER. A política ICP-Brasil A1 a A4 exige OID abaixo de `2.16.76.1.2.[1–4]`.

A verificação de LCRs ocorre para todos os certificados subordinados do caminho reconhecido. O código verifica a assinatura com a chave do emissor, a vigência e a autorização de assinatura de LCR. O validador PKIX verifica escopo dos pontos de distribuição, extensões críticas e cobertura de motivos. Diagnósticos exibem somente o host público e o resultado. Uma revogação aplicável confirmada bloqueia a operação, inclusive se faltar outra LCR ou a política de qualificação. A resposta a falha de revogação é reduzir a classificação para o selo genérico. O link do VALIDAR aparece para cadeias reconhecidas ICP-Brasil ou Gov.br. A indicação qualificada exige a raiz ICP-Brasil, a política, o caminho e a revogação completos.

Para decidir o bloqueio, Bouncy Castle 2.6.2 sinaliza a revogação por um texto fixo da exceção PKIX. Os testes cobrem revogação do titular e da emissora, cache e escopo indevido. Reexecute esses testes em toda atualização do Bouncy Castle.

O cliente de LCR usa HTTP e HTTPS somente para pontos de distribuição de caminhos reconhecidos. A conexão é feita para o IP público resolvido, com TLS padrão quando HTTPS, portas padrão e sem cookies, proxy ou autenticação. O código rejeita usuários, consultas, fragmentos e endereços locais, controla redirecionamentos e proíbe downgrade de HTTPS. Cada requisição tem 8 segundos e limite de 20 MB. O cache guarda LCRs públicas com cobertura confirmada e é revalidado. HTTP com verificação criptográfica é necessário para autoridades com pontos de distribuição públicos legados. O transporte explícito para LCRs usa sockets gerenciados. O Info.plist mantém o App Transport Security padrão.

A coleta de LCRs também ocorre quando a política ICP-Brasil está ausente em uma cadeia reconhecida.

## PDFs

O limite de 40 MB contém o uso de memória do editor e do modo intermediário do iText no iPhone 8. O iText faz atualização incremental. PDFs criptografados, certificados com DocMDP ou com FieldMDP ativo são recusados. Documentos de trabalho ficam no diretório temporário, excluído de backup. A aplicação elimina cópias incompletas em erros ou cancelamento, apaga a origem temporária ao abrir outro PDF e limpa sessões antigas no próximo início. A exclusão em APFS remove a referência ao arquivo. Sobrescrita física de blocos em armazenamento flash fica a cargo da plataforma.

A gravação de destino apenas ocorre para o PDF já verificado. Pastas externas ficam sob as políticas de backup e sincronização do provedor que o usuário escolheu. Para manter a cópia de saída no aparelho, escolha **No Meu iPhone**. Nenhum serviço de assinatura, carimbo do tempo, LTV, anúncios ou telemetria é configurado. O uso do texto qualificado reproduz uma regra do aplicativo e não constitui homologação ou certificação pelo ITI.

# Uploads (flyer do evento)

## Resumo

- Um módulo global de upload (`Services/Storage`), reaproveitável por qualquer recurso que tenha arquivo. Hoje só o flyer do evento usa. Um recurso novo (ex.: foto de artista) não muda nada no módulo: guarda a key numa coluna e injeta `IFileAttacher` e `IFileUrls` (ver [Usar em um recurso novo](#usar-em-um-recurso-novo)).
- Só imagem: JPEG, PNG ou WebP, até 10 MB (`UploadPolicy`). Não existe tipo de upload.
- O arquivo vai **direto do cliente para o bucket**, com uma URL pré-assinada de `PUT`. A API não recebe o arquivo: só entrega a URL e confere o arquivo quando o recurso recebe a key.
- Storage: **Cloudflare R2**, que é compatível com S3. O código usa o `AWSSDK.S3` apontando para o endpoint do R2. Em desenvolvimento, use um bucket separado no R2 (ex.: `ticketing-dev`).
- **A URL de upload (`PUT`) expira** (`Storage:UploadUrlMinutes`, 10 min). **A leitura (`GET`) não expira:** o bucket é público, e o banco guarda só a key. A resposta monta a URL pública (`Storage:PublicBaseUrl` + key). Por isso ela pode ficar no cache do Redis e do CDN sem quebrar.
- Sem compressão por enquanto. O limite é 10 MB por flyer. Se o `GET` ficar pesado no front, a compressão entra numa segunda etapa.

## Fluxo

```
1. POST /api/uploads                { "contentType": "image/png", "size": 2481152 }
   → 200 { "uploadUrl": "...", "key": "uploads/<userId>/<guid>.png", "expiresAt": "..." }

2. PUT {uploadUrl}                  corpo = o arquivo, Content-Type: image/png   (direto no R2)

3. POST /api/events                 { ..., "flyerKey": "uploads/<userId>/<guid>.png" }
   PUT  /api/events/{id}            { ..., "flyerKey": ... }
   → EventResponse { ..., "flyerKey": "...", "flyerUrl": "https://<PublicBaseUrl>/uploads/..." }
```

- `POST /api/uploads` é só para admin e organizer. O request valida o content type (`image/jpeg`, `image/png` ou `image/webp`) e o tamanho (1 byte a 10 MB). Um erro nesses campos volta `400 InvalidParameters`.
- O `Content-Type` faz parte da assinatura. O `PUT` precisa mandar exatamente o content type pedido, senão o R2 recusa com `403`.
- O `PUT /api/events/{id}` substitui os dados do evento, e o flyer também:
  - **a mesma key** mantém o flyer, sem nova checagem;
  - **uma key nova** troca o flyer, e o arquivo antigo é apagado depois do save;
  - **`null`, ou o campo ausente,** remove o flyer e apaga o arquivo.
- Apagar um evento em rascunho também apaga o flyer.
- A listagem (`EventSummaryResponse`) traz o `flyerUrl`, para o card do front.

## Checagens ao receber a key

`FileAttacher.AttachAsync`, chamado pelo `EventService`. A mesma key do evento passa direto, sem chamar o storage:

1. **A key é do caller** (`uploads/{callerId}/{guid}.{ext}`). A key de outro evento aparece na URL pública dele. Sem essa checagem, outro organizer poderia anexar o mesmo arquivo e depois apagá-lo ao trocar o próprio flyer. Nem admin anexa arquivo de outra pessoa.
2. **O arquivo existe** (`HEAD`). Se não existe, ele ainda não foi enviado ou a URL expirou antes do envio.
3. **O tamanho é de no máximo 10 MB.** A URL pré-assinada de `PUT` não limita o tamanho, então o limite é conferido aqui. Um arquivo acima do limite é apagado.
4. **O content type gravado é aceito.**

Falha → `400 InvalidUpload`. Se o R2 está fora do ar ou dá timeout → `502 FileStorageUnavailable`, e nada muda. Sem a seção `Storage` → `503 FileStorageNotConfigured`. Para usar a mesma key em dois eventos não precisa de checagem: o índice único em `events.flyer_key` impede, e a API responde `409 Conflict`.

## Configurar o R2

1. **Bucket:** crie um para produção e outro para dev (ex.: `ticketing` e `ticketing-dev`).
2. **Leitura pública:** em *Settings → Public access*, ligue o **r2.dev subdomain** ou conecte um domínio próprio. A URL que aparece é o `Storage:PublicBaseUrl`. O r2.dev tem rate limit e não passa pelo cache do Cloudflare, mas serve para portfólio. O domínio próprio passa pelo CDN.
3. **Token:** em *R2 → Manage API tokens*, crie um token com **Object Read & Write** restrito ao bucket. O *Access Key ID* e o *Secret Access Key* vão para `Storage:AccessKeyId` e `Storage:SecretAccessKey`. O endpoint `https://<account-id>.r2.cloudflarestorage.com` vai em `Storage:ServiceUrl`, **sem o nome do bucket no fim**. O painel mostra a "S3 API" com o bucket no fim; tire o bucket de lá e coloque em `Storage:Bucket`. Com um path no `ServiceUrl`, a API considera o storage não configurado (`503`).
4. **CORS:** necessário quando o upload sai do browser. O Postman e o curl não precisam. Em *Settings → CORS policy*:

```json
[
  {
    "AllowedOrigins": ["http://localhost:5173", "https://<front>"],
    "AllowedMethods": ["PUT"],
    "AllowedHeaders": ["Content-Type"],
    "MaxAgeSeconds": 3600
  }
]
```

Config (`appsettings.json` em dev, variáveis de ambiente no Heroku):

| Chave | Exemplo |
|---|---|
| `Storage:ServiceUrl` / `Storage__ServiceUrl` | `https://<account-id>.r2.cloudflarestorage.com` |
| `Storage:Region` | `auto` (o padrão) |
| `Storage:AccessKeyId` | Access Key ID do token |
| `Storage:SecretAccessKey` | Secret Access Key do token |
| `Storage:Bucket` | `ticketing-dev` |
| `Storage:PublicBaseUrl` | `https://pub-xxxx.r2.dev` |
| `Storage:UploadUrlMinutes` | `10` (de 1 a 60) |

Nada é validado na subida, e o cliente S3 só é criado no primeiro upload. Sem a seção, ou com ela inválida (ex.: o bucket no `ServiceUrl`), a API sobe normal e só o upload falha: `POST /api/uploads` e um `flyerKey` novo respondem `503 FileStorageNotConfigured`, e o `flyerUrl` vem `null`. Isso só acontece em ambiente local ou de teste de carga, porque a config de produção sempre leva a seção.

O cliente S3 usa *path style* e envia checksum só quando é obrigatório (`WHEN_REQUIRED`), como o R2 recomenda para os SDKs novos da AWS.

## Usar em um recurso novo

O módulo tem três interfaces pequenas, e cada consumidor recebe só a que usa:

| Interface | Quem usa | O que faz |
|---|---|---|
| `IUploadService` | `UploadsController` | Gera a URL pré-assinada de `PUT`. |
| `IFileAttacher` | o service do recurso (`EventService`) | `AttachAsync(keyAtual, keyNova, caller)` confere a key nova e devolve um `FileAttachment`; `Detach(keyAtual)` remove o arquivo. |
| `IFileUrls` | o service do recurso | Monta a URL pública a partir da key. |

O recurso salva o `FileAttachment.Key` e chama `CommitAsync()` **depois** do save, que apaga o arquivo que deixou de ser usado. Se o save falhar, o commit não roda e o recurso continua com o arquivo antigo.

```csharp
var flyer = await fileAttacher.AttachAsync(ev.FlyerKey, request.FlyerKey, caller, cancellationToken);
if (!flyer.IsSuccess) return ServiceResult<EventResponse>.Failure(flyer.Error!.Value);

ev.FlyerKey = flyer.Data!.Key;
await eventRepository.SaveChangesAsync(cancellationToken);
await flyer.Data.CommitAsync();
```

Para a coluna, use um índice único filtrado (`flyer_key IS NOT NULL`), como em `events`: o mesmo arquivo não pode estar em dois registros, senão trocar um apagaria o do outro.

## Teste manual

Não há teste de integração do `S3FileStorage`: o MinIO não publica mais imagem Docker, e a decisão foi testar contra o bucket de dev do R2. A regra do upload tem teste unitário (`UploadServiceTests`, `FileAttacherTests`, `UploadPolicyTests`, `PublicFileUrlsTests`, `UploadDtosValidationTests`, e `S3FileStorageTests` e `FileStorageServiceCollectionExtensionsTests` para a API sem a seção `Storage`) e a do evento também (`EventServiceTests`).

1. Login como organizer, depois `POST /api/uploads`.
2. `curl -X PUT -H "Content-Type: image/png" --data-binary @flyer.png "<uploadUrl>"` → `200`.
3. `POST /api/events` com o `flyerKey` → o `flyerUrl` abre a imagem no browser.
4. `PUT /api/events/{id}` com outro flyer → o arquivo antigo some do bucket.

## Pendências

- [ ] **Compressão e redimensionamento** (ex.: WebP com até ~1600 px), se o `GET` do flyer ficar pesado no front.
- [ ] **Arquivos órfãos:** um upload que nunca é anexado a um evento fica no bucket. Uma lifecycle rule por prefixo não separa órfão de anexado. Uma saída é subir para `tmp/` e mover ao anexar, com uma regra que apaga `tmp/` depois de 1 dia.
- [ ] **`Cache-Control` do objeto:** a key muda a cada troca de flyer, então o arquivo poderia ser `immutable` por um ano no CDN (só vale com domínio próprio).

# AWS EC2 deployment

This runbook deploys the current single-instance application with Docker Compose.
PostgreSQL and Cassandra remain on the EC2 instance, SES sends email, and nginx
terminates HTTPS using a Let's Encrypt certificate. This is a low-cost demo
deployment, not a highly available production architecture.

## Before launching AWS resources

- SES identity and SMTP credentials are in `us-east-2` (US East, Ohio). EC2 can
  run in another region; using `us-east-2` simply keeps the AWS resources
  together. If EC2 is in another region, keep the SES SMTP host set to
  `email-smtp.us-east-2.amazonaws.com`.
- Set an AWS Budget alert so instance, storage, public IPv4, and data-transfer
  charges do not outlive the demo budget.
- Create an Ubuntu 24.04 EC2 instance with at least 4 GiB RAM and an encrypted
  EBS volume. A `t3.medium` is the smallest reasonable starting point for the
  app, PostgreSQL, and Cassandra together; monitor memory and resize if needed.
- Configure its security group to allow inbound TCP 80 and 443 from the
  internet. Allow TCP 22 only from your current public IP. Do not open database
  ports 5432 or 9042.
- Allocate and associate a stable public IPv4 address (Elastic IP), then create
  DNS records at your domain's DNS provider:
  - `A` record for `@` to the EC2 public IPv4 address.
  - `CNAME` record for `www` to `esevents.net`.

Wait until both `esevents.net` and `www.esevents.net` resolve to the instance
before requesting the HTTPS certificate.

## Prepare the instance

Install Docker Engine and the Docker Compose plugin using Docker's official
instructions for Ubuntu. Clone the repository to a stable location, for example
`/opt/esevents`, then create the server-only environment file:

```bash
cd /opt/esevents
cp .env.production.example .env.production
```

Edit `.env.production` on the instance:

- Set `POSTGRES_PASSWORD` to a long random value. Hex-only values avoid
  connection-string delimiter problems.
- Set `SES_SMTP_USERNAME` and `SES_SMTP_PASSWORD` to **SES SMTP credentials**,
  not AWS console credentials or ordinary IAM access keys.
- Keep the SMTP host for `us-east-2`: `email-smtp.us-east-2.amazonaws.com`.
- Set `AWS_REGION` and `PROFILE_IMAGES_S3_BUCKET` for a private profile-image
  bucket, and attach an EC2 instance role with access to that bucket. Follow
  the [profile image storage instructions](README.md#profile-image-storage),
  including the IMDSv2 container hop-limit requirement.

  Chat image attachments default to a separate persistent local Docker volume.
  Keep that volume in your backup plan and monitor free disk space. To opt into
  private S3 attachment storage, configure `CHAT_ATTACHMENTS_PROVIDER=S3` and
  `CHAT_ATTACHMENTS_S3_BUCKET`, then grant the EC2 role object read/write/delete
  access only to that bucket's `chat-attachments/*` prefix. Profile-image prefix
  permissions alone are insufficient. Do not enable S3 until the bucket/IAM change
  and its costs are approved. See [chat image sharing](README.md#chat-image-sharing)
  for upload limits, cleanup, and retention caveats. The attachment migration is
  additive; it creates `chat_attachments` without changing existing chat history.
  Voice clips use the same volume or S3 prefix. The application image installs
  FFmpeg for validating and converting recordings; ensure the EC2 instance has
  sufficient disk and CPU capacity. Microphone recording requires HTTPS.

Keep `.env.production` private and do not commit it. The sender address is
`no-reply@esevents.net`; the domain identity must be verified in the same SES
region. While SES production access is pending, SES sandbox restrictions still
apply, so test email can only go to verified recipients.

Build the application image:

```bash
docker compose --env-file .env.production -f docker-compose.prod.yml build userapi
```

## Issue the initial HTTPS certificate

Run this before starting nginx, because Certbot briefly binds port 80. Replace
the email with an address you monitor:

```bash
docker compose --env-file .env.production -f docker-compose.prod.yml --profile certbot run --rm --no-deps --service-ports certbot certonly --standalone --non-interactive --agree-tos --no-eff-email --email YOUR_EMAIL -d esevents.net -d www.esevents.net
```

Then start the stack:

```bash
docker compose --env-file .env.production -f docker-compose.prod.yml up -d
docker compose --env-file .env.production -f docker-compose.prod.yml ps
```

The web app applies PostgreSQL migrations on startup and initializes the
Cassandra schema. Database files and ASP.NET Core data-protection keys use
persistent Docker volumes. Before deploying a version with migrations, confirm
that a recent backup is complete and have a tested, isolated restore plan.
EBS snapshots are crash-consistent, do not include S3 objects, and restoring
the whole volume also rolls back other data written since the snapshot. Do not
restore over the production volume as a test. A single instance has no
automatic failover.

## Verify the deployment

- Open `https://esevents.net` and confirm the browser reports a valid
  certificate.
- Register a test account, sign in, and verify calendar and chat behavior.
- Test an email flow using a recipient permitted by the current SES account
  status. SES approval is separate from domain verification.
- Restart the app and confirm persisted accounts and data remain available:

  ```bash
  docker compose --env-file .env.production -f docker-compose.prod.yml restart userapi
  ```

## Renew the HTTPS certificate

The initial certificate uses Certbot's standalone HTTP challenge. For renewal,
stop nginx briefly so Certbot can bind port 80, renew, then restart nginx:

```bash
docker compose --env-file .env.production -f docker-compose.prod.yml stop nginx
docker compose --env-file .env.production -f docker-compose.prod.yml --profile certbot run --rm --no-deps --service-ports certbot renew
renewal_status=$?
docker compose --env-file .env.production -f docker-compose.prod.yml up -d nginx
exit "$renewal_status"
```

Schedule this sequence on the EC2 host (for example, weekly with cron). Ensure
the nginx restart runs even if renewal fails, so the site is not left offline.
Let's Encrypt certificates expire, so do not rely on a one-time issuance.

## Important limitations

- PostgreSQL, Cassandra, the app, and nginx all share one EC2 instance and one
  availability zone. Take backups and monitor disk and memory.
- Cassandra is configured as a single-node cluster with replication factor 1;
  it is not highly available.
- The application has in-process chat/circuit registries. Keep one app
  instance; scaling it horizontally requires a distributed SignalR backplane
  and distributed access-revocation handling.
- Use the same Compose file and `.env.production` for subsequent deploys:

  ```bash
  docker compose --env-file .env.production -f docker-compose.prod.yml up -d --build
  ```

# Wellness Center Core API

This API is an unauthenticated **local development prototype**, not a production service. It starts only in the Development environment and listens on localhost over HTTP (port 5175 by default). Do not expose it through a proxy, tunnel, port forwarding, or a shared machine: local clients can read and modify all records, including payment and consent tokens. Use only disposable development data. Authentication, authorization, HTTPS, and domain-specific access controls are required before any deployment.

Run the API project using its `http` launch profile. Open `http://localhost:5175/openapi/v1.json` for the generated API description. Set `LocalApi:Port` to change the localhost port, and configure `ConnectionStrings:DefaultConnection` for the existing SQL Server database. The API does not create, migrate, or seed the database.

Each route below supports `GET /`, `GET /{id}`, `POST /`, `PUT /{id}`, and `DELETE /{id}`. POST requires a zero or omitted ID. PUT replaces the mapped values and accepts an omitted/zero ID or one matching the route. Invalid model attributes or IDs return a validation problem; missing records return 404. The ID and user discriminator are managed by the API.

- `/users` (base User records only)
- `/members`, `/staff`, `/household-accounts` (the corresponding User subtypes)
- `/households`, `/staff-schedules`, `/reservations`, `/billing-records`
- `/attendance-logs`, `/maintenance-tickets`, `/policy-consents`

These are database-record operations, not completed business workflows. For example, creating a reservation does not check capacity, and modifying a billing record does not process a payment. Staff schedule shift dates are not currently persisted by the model. The context does not map `ProgramSession`, `ServiceCatalog`, `MembershipPlan`, or `TrainerAppointment`, so this API does not expose them. No relational integrity or workflow checks beyond existing model validation are implied.

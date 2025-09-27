# BffReactSolutionMerge

This repository demonstrates a **Backend-for-Frontend (BFF)** architecture with a merged .NET API and a React UI.  

It contains:

- **Backend API** → (Merged BffServer + JwtApi)
- **Frontend UI** → (ReactUI_BFF built with React + Vite)

---

## 📂 Project Structure

```
BffReactSolutionMerge/
│── .gitignore
│── .gitattributes
│── BffReactSolutionMerge.sln
│── README.md
│
├── JwtApi/              # Legacy API logic (merged into BffServer)
├── BffServer/           # BFF + API (merged JwtApi controllers/services here)
└── ReactUI_BFF/         # React frontend (Vite + React)
```

---

## ⚙️ Backend (BffServer + JwtApi)

The backend is a **.NET 6/7 Web API** project that acts as:

- A **BFF (Backend-for-Frontend)** for the React UI
- An **API layer**, merging:
  - Old `JwtApi` functionality (JWT-based endpoints)
  - New `BffServer` endpoints (session handling)

### Features
- ✅ JWT-based authentication (from old JwtApi)
- ✅ Session-based auth (BFF)
- ✅ Students & Teachers CRUD endpoints
- ✅ Login / Logout endpoints
- ✅ API proxying for ReactUI_BFF

### Run the API
```sh
cd BffServer
dotnet restore
dotnet run
```

By default, the API starts at:
```
https://localhost:54451
```

---

## 💻 Frontend (ReactUI_BFF)

The frontend is a **React app with Vite**.  

It talks to the backend only through **BFF endpoints** (`/bff/*`) so that:
- Tokens are **not exposed in the browser**
- Authentication is handled server-side
- React only consumes session cookies

### Features
- 🔑 Login & Logout UI
- 👩‍🎓 Students management
- 👨‍🏫 Teachers management
- 📡 API calls using `fetch` with `credentials: include`

### Run the UI
```sh
cd ReactUI_BFF
npm install
npm run dev
```

By default, the UI starts at:
```
https://localhost:5173
```

---

## 🔐 Authentication Flow

1. User logs in via `/bff/login` → backend issues a **secure session cookie**.  
2. React UI calls `/bff/*` endpoints with `credentials: include`.  
3. The backend validates the session and proxies the request.  
4. **No JWT token is exposed** in the browser.  

---

## 🚀 Development Notes

- **Proxy Setup**:  
  Configured in `vite.config.js` so that `/bff/*` requests are forwarded to the backend at `https://localhost:54451`.

- **Without CSRF**:  
  This setup uses **session cookies only**, no CSRF token.  
  (For stronger protection, you can enable CSRF later).

- **Postman Testing**:  
  - You can still call `/bff/*` endpoints from Postman by sending the session cookie.  
  - Example: `POST https://localhost:54451/bff/students`

---

## 📦 Build & Deployment

### Build API
```sh
cd BffServer
dotnet publish -c Release -o ./publish
```

### Build UI
```sh
cd ReactUI_BFF
npm run build
```

This generates production-ready files under:
```
ReactUI_BFF/dist
```

You can serve `dist/` with any static file server or host it behind your API.

---

## 📝 Summary

- **Backend API** → Merged `BffServer + JwtApi`
- **Frontend UI** → React app (`ReactUI_BFF`)
- **Auth** → JWT (legacy) + Session cookies (BFF)
- **Security** → No tokens in browser, session cookies only

```
Backend API:   https://localhost:54451
Frontend UI:   https://localhost:5173
```

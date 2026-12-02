--
-- PostgreSQL database dump
--

\restrict gowgarage

-- Dumped from database version 17.12 (Debian 17.12-1.pgdg13+1)
-- Dumped by pg_dump version 17.12 (Debian 17.12-1.pgdg13+1)

SET statement_timeout = 0;
SET lock_timeout = 0;
SET idle_in_transaction_session_timeout = 0;
SET transaction_timeout = 0;
SET client_encoding = 'UTF8';
SET standard_conforming_strings = on;
SELECT pg_catalog.set_config('search_path', '', false);
SET check_function_bodies = false;
SET xmloption = content;
SET client_min_messages = warning;
SET row_security = off;

SET default_tablespace = '';

SET default_table_access_method = heap;

--
-- Name: recebimentos; Type: TABLE; Schema: public; Owner: -
--

CREATE TABLE public.recebimentos (
    id integer NOT NULL,
    orcamento_id integer,
    cliente text,
    descricao text,
    valor numeric(12,2),
    vencimento date,
    status text DEFAULT 'pendente'::text,
    forma_pagamento text,
    pago_em timestamp with time zone,
    criado_em timestamp with time zone DEFAULT now()
);


--
-- Name: TABLE recebimentos; Type: COMMENT; Schema: public; Owner: -
--

COMMENT ON TABLE public.recebimentos IS 'Contas a receber da oficina';


--
-- Name: COLUMN recebimentos.orcamento_id; Type: COMMENT; Schema: public; Owner: -
--

COMMENT ON COLUMN public.recebimentos.orcamento_id IS 'Orçamento de origem (opcional; sem FK — está em outro banco)';


--
-- Name: COLUMN recebimentos.status; Type: COMMENT; Schema: public; Owner: -
--

COMMENT ON COLUMN public.recebimentos.status IS 'pendente / pago';


--
-- Name: recebimentos_id_seq; Type: SEQUENCE; Schema: public; Owner: -
--

CREATE SEQUENCE public.recebimentos_id_seq
    AS integer
    START WITH 1
    INCREMENT BY 1
    NO MINVALUE
    NO MAXVALUE
    CACHE 1;


--
-- Name: recebimentos_id_seq; Type: SEQUENCE OWNED BY; Schema: public; Owner: -
--

ALTER SEQUENCE public.recebimentos_id_seq OWNED BY public.recebimentos.id;


--
-- Name: recebimentos id; Type: DEFAULT; Schema: public; Owner: -
--

ALTER TABLE ONLY public.recebimentos ALTER COLUMN id SET DEFAULT nextval('public.recebimentos_id_seq'::regclass);


--
-- Data for Name: recebimentos; Type: TABLE DATA; Schema: public; Owner: -
--

COPY public.recebimentos (id, orcamento_id, cliente, descricao, valor, vencimento, status, forma_pagamento, pago_em, criado_em) FROM stdin;
\.


--
-- Name: recebimentos_id_seq; Type: SEQUENCE SET; Schema: public; Owner: -
--

SELECT pg_catalog.setval('public.recebimentos_id_seq', 1, false);


--
-- Name: recebimentos recebimentos_pkey; Type: CONSTRAINT; Schema: public; Owner: -
--

ALTER TABLE ONLY public.recebimentos
    ADD CONSTRAINT recebimentos_pkey PRIMARY KEY (id);


--
-- Name: ix_recebimentos_status; Type: INDEX; Schema: public; Owner: -
--

CREATE INDEX ix_recebimentos_status ON public.recebimentos USING btree (status);


--
-- Name: ix_recebimentos_vencimento; Type: INDEX; Schema: public; Owner: -
--

CREATE INDEX ix_recebimentos_vencimento ON public.recebimentos USING btree (vencimento);


--
-- PostgreSQL database dump complete
--

\unrestrict gowgarage

